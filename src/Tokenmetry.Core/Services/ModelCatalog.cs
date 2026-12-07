using System.Collections.Concurrent;
using Tokenmetry.Core.Abstractions;
using Tokenmetry.Core.Models;

namespace Tokenmetry.Core.Services;

/// <summary>一次身份解析的结果（I-035）：<see cref="Id"/> 是聚合与计价共用的规范身份。</summary>
/// <param name="Id">规范模型 ID；未关联时是别名解析后的原始名（保持"不猜"）。</param>
/// <param name="LookupName">别名解析后的原始拼写（未命中也原样保留）——导入两层价格匹配按它进行：
/// 快照的家族模式是按拼写做包含判定，归一化 ID 会打坏点号条目的命中。</param>
/// <param name="Definition">命中的目录条目；未关联为 null。</param>
/// <param name="Kind">关联方式（别名 / 精确 / 家族 / 未关联）。</param>
public readonly record struct ModelIdentity(
    string Id,
    string LookupName,
    ModelDefinition? Definition,
    ModelMatchKind Kind)
{
    /// <summary>是否已关联到目录条目。</summary>
    public bool IsLinked => Kind != ModelMatchKind.None;
}

/// <summary>
/// 模型目录（I-035）：全应用<b>唯一的模型身份出处</b>——把三层来源合成一份"模型配置表"，
/// 并提供 原始名 → 模型 ID 的解析，使聚合、计价、厂商 / 图标读同一个身份。
/// <list type="bullet">
/// <item><b>三层合成</b>：内置快照（离线兜底 / 对账锚）→ models.dev 远程（按 ID 覆盖快照值，但保留
/// 快照的家族匹配规则）→ 用户条目（逐字段覆盖）。<see cref="Definitions"/> 是合成后的表（UI + 身份解析用）。</item>
/// <item><b>计价分层不合并</b>：<see cref="UserEntries"/> / <see cref="RemoteEntries"/> /
/// <see cref="SnapshotEntries"/> 三份计价条目保持分层与既有回退顺序——合并成一份会丢掉
/// "远程精确 + 快照家族"的分工（对账口径，I-025 锚点纪律）。</item>
/// <item><b>身份解析</b>（<see cref="ResolveIdentity"/>）：用户别名（精确、大小写敏感，优先级最高）
/// → ID / 来源键精确命中 → 归一化 ID（点号 / 斜杠折连字符）→ 候选名（去 provider 前缀、去 -fast 采集标记）
/// 逐个命中。全部收敛都是"对<b>已知</b>条目的判定"，不做拼写近似；未命中原样返回——
/// 这正是"数据里出现的名字都能在配置表里找到关联，找不到就等用户手动关联"的落点。</item>
/// <item>线程模型：更新（设置保存 / 远程刷新）整体换快照，读取侧无锁；与
/// <c>PricingEngine.UpdateOverrides</c>、<c>ModelAliasResolver.UpdateAliases</c> 同纪律。
/// 身份解析按原始名 memo（计价在采集管道逐记录经此）：缓存随快照整体换新，
/// 换新顺序"先 state 后缓存"+ 落缓存前核对 state 未换，旧快照的解不可能污染新缓存。</item>
/// </list>
/// </summary>
public sealed class ModelCatalog : IModelNameResolver
{
    private readonly IRemotePricingSource? _remoteSource;
    private readonly IReadOnlyList<ModelPriceEntry> _snapshotEntries;
    private readonly ModelAliasResolver _aliasResolver = new();

    /// <summary>用户条目原始配置（未装订）；装订后的表在 <see cref="_state"/> 里。</summary>
    private volatile ModelDefinitionOverride[] _userOverrides = [];

    /// <summary>身份解析 memo（key = 原始模型名）；只随 <see cref="RebuildState"/> 整体换新，不 Clear。</summary>
    private volatile ConcurrentDictionary<string, ModelIdentity> _identityCache = new(StringComparer.Ordinal);

    private volatile State _state;

    public ModelCatalog(
        IRemotePricingSource? remoteSource = null,
        IEnumerable<ModelDefinitionOverride>? userDefinitions = null,
        IEnumerable<KeyValuePair<string, string>>? aliases = null,
        IReadOnlyList<ModelPriceEntry>? snapshotEntries = null)
    {
        _remoteSource = remoteSource;
        _snapshotEntries = snapshotEntries ?? BuiltinPricingSnapshot.Entries;
        _aliasResolver.UpdateAliases(aliases ?? []);
        _userOverrides = NormalizeOverrides(userDefinitions);
        _state = Build(); // 构造期 memo 已随字段初始化器新建，无需 RebuildState 的换缓存步骤
    }

    /// <summary>合成后的模型配置表（按 ID 序数排序；含无价条目——无价 ≠ 不存在）。</summary>
    public IReadOnlyList<ModelDefinition> Definitions
    {
        get
        {
            EnsureCurrent();
            return _state.Definitions;
        }
    }

    /// <summary>用户层计价条目（有价的用户覆盖 / 自建条目），计价第一档。</summary>
    public IReadOnlyList<ModelPriceEntry> UserEntries => _state.UserEntries;

    /// <summary>
    /// 带 Provider 前缀作用域的用户计价条目（P-001 T4）：scope 不进归一键，由引擎按"原始名
    /// 最后一个 '/' 之前的完整 provider 路径"精确比对；作用域条目不进全局定义表，
    /// 绝不冒充裸名 / 官方价。
    /// </summary>
    public IReadOnlyList<ScopedUserPrice> ScopedUserEntries => _state.ScopedUserEntries;

    /// <summary>官方价目录内的 models.dev 远程条目（计价第二档）；非官方价模型只进
    /// <see cref="Definitions"/>（无价），不进计价层。</summary>
    public IReadOnlyList<ModelPriceEntry> RemoteEntries
    {
        get
        {
            EnsureCurrent();
            return _state.RemoteEntries;
        }
    }

    /// <summary>内置快照条目（计价第三档，含家族匹配规则）。</summary>
    public IReadOnlyList<ModelPriceEntry> SnapshotEntries => _state.SnapshotEntries;

    /// <summary>
    /// 设置 → 用户层条目的唯一合并口径（I-038 兼容桥）：新字段 <c>ModelDefinitions</c> 全量收下，
    /// 旧字段 <c>PricingOverrides</c> 经 <see cref="ModelDefinitionOverride.FromLegacy"/> 折算后并入，
    /// 新旧同 ID 时以新字段为准（用户已在设置页编辑过这条）。旧字段在 settings.json 里只读不写，
    /// 合并每次现算、无状态。<b>所有</b>装配与热更新入口（AppServices 装配、设置页 VM 构造与保存）
    /// 都必须经这里——单独传 <c>ModelDefinitions</c> 会把旧字段折算出的条目从目录里冲掉，
    /// 用户的旧价格覆盖随之静默失效（I-038 TC-001 在引擎直连层测不到这个缝）。
    /// </summary>
    public static IReadOnlyList<ModelDefinitionOverride> MergeUserDefinitions(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var current = settings.ModelDefinitions.Where(definition => definition is not null).ToList();
        var legacy = settings.PricingOverrides
            .Select(ModelDefinitionOverride.FromLegacy)
            .Where(definition => definition is not null)
            .Select(definition => definition!)
            // 新旧同 ID 时以新字段为准（用户已在设置页编辑过这条）。
            .Where(legacyOverride => current.All(definition => !string.Equals(
                ModelId.Normalize(definition.Id),
                ModelId.Normalize(legacyOverride.Id),
                StringComparison.OrdinalIgnoreCase)));
        return current.Concat(legacy).ToArray();
    }

    /// <summary>用户条目原始配置（设置页编辑对象的回读；含未生效的无效条目）。</summary>
    public IReadOnlyList<ModelDefinitionOverride> UserOverrides => _userOverrides;

    /// <summary>替换用户条目（设置保存后调用；线程安全）。无效条目（ID 不合约定）剔除。</summary>
    public void UpdateUserDefinitions(IEnumerable<ModelDefinitionOverride>? userDefinitions)
    {
        _userOverrides = NormalizeOverrides(userDefinitions);
        RebuildState();
    }

    /// <summary>替换别名映射（原始名 → 模型 ID；设置保存后调用；线程安全）。</summary>
    public void UpdateAliases(IEnumerable<KeyValuePair<string, string>>? aliases)
    {
        _aliasResolver.UpdateAliases(aliases ?? []);
        RebuildState();
    }

    /// <summary>按 ID 取条目（含大小写 / 归一化折叠）；未登记返回 null。</summary>
    public ModelDefinition? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        EnsureCurrent();
        return _state.Lookup.TryGetValue(id.Trim(), out var definition)
            ? definition
            : _state.Lookup.TryGetValue(ModelId.Normalize(id), out var normalized)
                ? normalized
                : null;
    }

    /// <summary>原始模型名 → 身份（<see cref="IModelNameResolver"/> 实现：未关联时即别名解析结果）。</summary>
    public string Resolve(string rawModelName) => ResolveIdentity(rawModelName).Id;

    /// <summary>
    /// 原始模型名 → 身份（含命中条目与关联方式）。解析次序见类型说明；
    /// 未关联时 <see cref="ModelIdentity.Id"/> 为别名解析后的名字，不变更原始名的拼写。
    /// 结果按原始名 memo（不同模型名集合很小，而计价在采集管道逐记录经此——memo 把
    /// 家族兜底的全目录扫描从"每条记录"摊到"每个名字一次"）。
    /// </summary>
    public ModelIdentity ResolveIdentity(string? rawModelName)
    {
        if (string.IsNullOrWhiteSpace(rawModelName))
        {
            return new ModelIdentity(rawModelName ?? string.Empty, rawModelName ?? string.Empty, null, ModelMatchKind.None);
        }

        var cache = _identityCache;
        if (cache.TryGetValue(rawModelName, out var cached))
        {
            return cached;
        }

        EnsureCurrent();
        var state = _state;
        var identity = ResolveIdentityCore(rawModelName, state);
        if (ReferenceEquals(state, _state))
        {
            // 只往取到的快照缓存里落、且仅当 state 未被换过——旧快照的解不可能污染新缓存。
            cache.TryAdd(rawModelName, identity);
        }

        return identity;
    }

    /// <summary>一次身份解析的纯判定（无缓存副作用）；解析次序见类型说明。</summary>
    private ModelIdentity ResolveIdentityCore(string rawModelName, State state)
    {
        // 1) 用户别名规则优先（精确、大小写敏感；链式跟进由 ModelAliasResolver 承担）。
        var aliased = _aliasResolver.Resolve(rawModelName);
        if (!string.Equals(aliased, rawModelName.Trim(), StringComparison.Ordinal))
        {
            // 规则命中即用户显式指派：目录里恰有该名字时把条目一并带出（价格 / 图标跟着走），
            // 关联方式仍如实记为「别名」。
            var aliasHit = LookupByName(state, aliased);
            if (aliasHit is not null)
            {
                return new ModelIdentity(aliasHit.Id, aliased, aliasHit, ModelMatchKind.Alias);
            }

            // 别名落空回落：目标不在目录时不得压掉原始名的直接命中（典型：用户条目按原始名
            // ID 建了价，又配了一条目标还没进目录的别名）。回落按原始名再查一次，查到就按它
            // 聚合与计价；仍查不到才返回别名解析名（保持"不猜"）。
            var fallbackHit = LookupByName(state, rawModelName);
            if (fallbackHit is not null)
            {
                return new ModelIdentity(fallbackHit.Id, rawModelName.Trim(), fallbackHit, ModelMatchKind.Alias);
            }

            return new ModelIdentity(aliased, aliased, null, ModelMatchKind.Alias);
        }

        var hit = LookupByName(state, aliased);
        if (hit is not null)
        {
            return new ModelIdentity(hit.Id, aliased, hit, ModelMatchKind.Exact);
        }

        // 2) 家族模式（仅快照规则）：候选名包含 pattern 即命中——带日期后缀的历史模型名走这里。
        var candidates = PricingModelMatcher.GetCandidates(aliased);
        foreach (var candidate in candidates)
        {
            var familyHit = LookupFamily(state, candidate);
            if (familyHit is not null)
            {
                return new ModelIdentity(familyHit.Id, aliased, familyHit, ModelMatchKind.Family);
            }
        }

        return new ModelIdentity(aliased, aliased, null, ModelMatchKind.None);
    }

    /// <summary>按名字（原文 / 归一化 / 候选名）查条目：三条路都只认"已知条目"，不猜。</summary>
    private static ModelDefinition? LookupByName(State state, string name)
    {
        if (state.Lookup.TryGetValue(name.Trim(), out var exact))
        {
            return exact;
        }

        var normalized = ModelId.Normalize(name);
        if (normalized.Length > 0 && state.Lookup.TryGetValue(normalized, out var byNormalized))
        {
            return byNormalized;
        }

        // 候选名（去 provider 前缀 / 去 "[pi] " 装饰 / 去 -fast 采集标记）逐个试——
        // 与计价候选链同源口径，保证"能计价的名字"与"能聚合的名字"是同一套判定。
        foreach (var candidate in PricingModelMatcher.GetCandidates(name))
        {
            if (state.Lookup.TryGetValue(candidate, out var byCandidate))
            {
                return byCandidate;
            }

            var candidateNormalized = ModelId.Normalize(candidate);
            if (candidateNormalized.Length > 0 && state.Lookup.TryGetValue(candidateNormalized, out var byCandidateNormalized))
            {
                return byCandidateNormalized;
            }
        }

        return null;
    }

    /// <summary>家族模式命中（仅带 <c>MatchPattern</c> 的条目），取最长模式（与既有计价口径一致）。</summary>
    private static ModelDefinition? LookupFamily(State state, string candidate)
    {
        ModelDefinition? best = null;
        var bestLength = -1;
        foreach (var definition in state.Definitions)
        {
            var pattern = definition.MatchPattern;
            if (string.IsNullOrEmpty(pattern)
                || pattern.Length <= bestLength
                || !candidate.Contains(pattern, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            best = definition;
            bestLength = pattern.Length;
        }

        return best;
    }

    /// <summary>远程快照换过对象（后台刷新）时重建合成表；未换时 O(1) 直读。</summary>
    private void EnsureCurrent()
    {
        if (_remoteSource is null)
        {
            return;
        }

        var state = _state;
        if (!ReferenceEquals(state.Remote, _remoteSource.Current))
        {
            RebuildState();
        }
    }

    /// <summary>
    /// 重建合成快照并整体换新身份 memo（不 Clear：换新即弃旧字典）。顺序必须是"先 state 后缓存"——
    /// <see cref="ResolveIdentity"/> 落缓存前的守卫依赖"state 未换 ⇒ 缓存也未换"；先换 state 才让该
    /// 蕴涵成立，反向顺序会让旧快照的解落进新缓存并存活到下一次换新。换新窗口内的读者拿旧缓存
    /// 最多命中一次旧值，与"整体换快照、读取侧无锁"的既有纪律同口径。
    /// </summary>
    private void RebuildState()
    {
        _state = Build();
        _identityCache = new ConcurrentDictionary<string, ModelIdentity>(StringComparer.Ordinal);
    }

    private static ModelDefinitionOverride[] NormalizeOverrides(IEnumerable<ModelDefinitionOverride>? userDefinitions)
    {
        return (userDefinitions ?? [])
            .Where(definition => definition is not null && definition.IsValid)
            .ToArray();
    }

    private State Build()
    {
        var remote = _remoteSource?.Current;
        IReadOnlyList<ModelPriceEntry> allRemoteEntries = remote?.Entries ?? [];
        // P-001：远程「计价」条目先经官方目录投影（白名单厂商 + 家族归属 + 海外店优先 + 归一键去重）——
        // 计价层只承认官方价，第三方/套餐条目不参与计价，同名压价（2026-10-21 事故）结构性不可能。
        // 投影只约束计价层：Definitions 仍收全量远程条目的身份（无价），否则非白名单厂商
        // （MiniMax 等）会连模型目录 / 搜索 / 计价器下拉都搜不到——无价 ≠ 不存在。
        IReadOnlyList<ModelPriceEntry> officialRemoteEntries = remote is null
            ? []
            : OfficialPricingCatalog.Project(allRemoteEntries);
        var byId = new Dictionary<string, ModelDefinition>(StringComparer.OrdinalIgnoreCase);

        // 第一层：内置快照。
        foreach (var entry in _snapshotEntries)
        {
            var definition = ModelDefinition.FromPriceEntry(entry, ModelDefinitionOrigin.Snapshot, sourceKey: null);
            if (definition.Id.Length > 0)
            {
                byId[definition.Id] = definition;
            }
        }

        // 第二层：官方价目录内的远程条目（按 ID 覆盖价格 / 显示名，但保留快照的家族匹配规则——
        // 那是历史名命中的唯一依据）。
        foreach (var entry in officialRemoteEntries)
        {
            var definition = ModelDefinition.FromPriceEntry(entry, ModelDefinitionOrigin.Remote, sourceKey: null);
            if (definition.Id.Length == 0)
            {
                continue;
            }

            if (byId.TryGetValue(definition.Id, out var snapshot) && snapshot.MatchPattern is { } pattern)
            {
                definition = CloneWithMatchPattern(definition, pattern);
            }

            byId[definition.Id] = definition;
        }

        // 第二层补：官方价目录之外的远程模型只进身份表（无价），供目录搜索 / 别名 / 计价器选择；
        // 同键多来源时优先 provider 与模型前缀一致的条目（官方店优先于中转站同名条目），保证刷新确定性。
        foreach (var (id, entry) in SelectUnpricedRemoteEntries(allRemoteEntries, byId))
        {
            byId[id] = ModelDefinition.FromPriceEntry(
                entry,
                ModelDefinitionOrigin.Remote,
                sourceKey: null,
                includePrice: false);
        }

        // 第三层：用户条目（逐字段覆盖；ID 不在导入层即用户自建条目）。
        // P-001 T4：带 Provider 作用域的条目不进全局定义表（否则会冒充裸名 / 官方价），
        // 只进作用域计价清单（ScopedUserPrice，Bind(null) 自建语义，不与导入层混价）。
        var scopedUserEntries = new List<ScopedUserPrice>();
        foreach (var definition in _userOverrides)
        {
            if (!string.IsNullOrWhiteSpace(definition.ProviderScope))
            {
                var bound = definition.Bind(null);
                if (bound.ToPriceEntry(includeMatchPattern: false) is { } scopedEntry)
                {
                    scopedUserEntries.Add(new ScopedUserPrice(
                        definition.ProviderScope!.Trim().ToLowerInvariant(), bound.Id, scopedEntry));
                }

                continue;
            }

            var id = ModelId.Normalize(definition.Id);
            byId.TryGetValue(id, out var imported);
            byId[id] = definition.Bind(imported);
        }

        var definitions = byId.Values
            .OrderBy(definition => definition.Id, StringComparer.Ordinal)
            .ToList();

        // 名字索引：ID、来源键、以及导入层的原始模型 id（点号 / 大小写变体的收敛入口）。
        var lookup = new Dictionary<string, ModelDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in definitions)
        {
            lookup[definition.Id] = definition;
            if (!string.IsNullOrWhiteSpace(definition.SourceKey))
            {
                lookup[definition.SourceKey!] = definition;
            }
        }

        foreach (var entry in _snapshotEntries.Concat(allRemoteEntries))
        {
            if (byId.TryGetValue(ModelId.Normalize(entry.ModelId), out var definition))
            {
                lookup[entry.ModelId] = definition;
            }
        }

        // 用户计价条目：取装订后的最终定义（含用户价与合并后的元数据），但清掉家族模式——
        // 用户条目的语义是"这个 ID 就是这价"，必须走精确档。
        // P-001 T4：作用域条目不在此列（否则经 byId 查到导入定义会被当成裸名用户条目冒充官方价）。
        var userEntries = _userOverrides
            .Where(definition => string.IsNullOrWhiteSpace(definition.ProviderScope))
            .Select(definition => byId.GetValueOrDefault(ModelId.Normalize(definition.Id)))
            .Where(definition => definition is not null)
            .Select(definition => definition!.ToPriceEntry(includeMatchPattern: false))
            .Where(entry => entry is not null)
            .Select(entry => entry!)
            .ToList();

        return new State(definitions, lookup, userEntries, scopedUserEntries, officialRemoteEntries.ToList(), _snapshotEntries, remote);
    }

    /// <summary>
    /// 从全量远程条目里挑出「官方价目录与导入层都没有」的模型，每个归一键一条：只进目录身份表
    /// （<see cref="ModelDefinitionOrigin.Remote"/> + 无价），不进计价层。同键多来源时优先
    /// provider 与模型名前缀一致的条目（官方店优先于中转站同名条目），再按 provider / 原始 ID
    /// 序数取先者——结果与输入顺序无关。
    /// </summary>
    private static IEnumerable<(string Id, ModelPriceEntry Entry)> SelectUnpricedRemoteEntries(
        IReadOnlyList<ModelPriceEntry> remoteEntries,
        IReadOnlyDictionary<string, ModelDefinition> knownDefinitions)
    {
        var chosen = new Dictionary<string, ModelPriceEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in remoteEntries)
        {
            var id = ModelId.Normalize(entry.ModelId);
            if (id.Length == 0 || knownDefinitions.ContainsKey(id))
            {
                continue;
            }

            if (!chosen.TryGetValue(id, out var current) || PreferUnpricedEntry(entry, current, id))
            {
                chosen[id] = entry;
            }
        }

        return chosen
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (pair.Key, pair.Value));
    }

    private static bool PreferUnpricedEntry(ModelPriceEntry candidate, ModelPriceEntry current, string id)
    {
        var candidateAligned = ProviderMatchesModelPrefix(candidate.Provider, id);
        var currentAligned = ProviderMatchesModelPrefix(current.Provider, id);
        if (candidateAligned != currentAligned)
        {
            return candidateAligned;
        }

        var providerOrder = string.Compare(candidate.Provider, current.Provider, StringComparison.Ordinal);
        return providerOrder != 0
            ? providerOrder < 0
            : string.Compare(candidate.ModelId, current.ModelId, StringComparison.Ordinal) < 0;
    }

    /// <summary>provider 是否是模型名前缀的来源（<c>minimax</c> 对 <c>minimax-m2-5</c>）——
    /// 用来在同键多来源里优先官方店、而不是任意中转站。</summary>
    private static bool ProviderMatchesModelPrefix(string? provider, string id)
    {
        var value = provider?.Trim().ToLowerInvariant();
        return !string.IsNullOrEmpty(value)
               && (string.Equals(id, value, StringComparison.Ordinal)
                   || id.StartsWith(value + "-", StringComparison.Ordinal));
    }

    private static ModelDefinition CloneWithMatchPattern(ModelDefinition definition, string pattern)
    {
        return new ModelDefinition
        {
            Id = definition.Id,
            Vendor = definition.Vendor,
            DisplayName = definition.DisplayName,
            LogoVendor = definition.LogoVendor,
            AvatarKind = definition.AvatarKind,
            AvatarLetter = definition.AvatarLetter,
            AvatarColor = definition.AvatarColor,
            AvatarImage = definition.AvatarImage,
            SourceKey = definition.SourceKey,
            Origin = definition.Origin,
            IsPriceOverridden = definition.IsPriceOverridden,
            IsMetadataOverridden = definition.IsMetadataOverridden,
            HasPrice = definition.HasPrice,
            InputPerMillion = definition.InputPerMillion,
            OutputPerMillion = definition.OutputPerMillion,
            CacheWritePerMillion = definition.CacheWritePerMillion,
            CacheReadPerMillion = definition.CacheReadPerMillion,
            LongContextThreshold = definition.LongContextThreshold,
            InputAboveThresholdPerMillion = definition.InputAboveThresholdPerMillion,
            OutputAboveThresholdPerMillion = definition.OutputAboveThresholdPerMillion,
            CacheWriteAboveThresholdPerMillion = definition.CacheWriteAboveThresholdPerMillion,
            CacheReadAboveThresholdPerMillion = definition.CacheReadAboveThresholdPerMillion,
            MatchPattern = pattern,
        };
    }

    /// <summary>一次合成的不变快照（整体替换，读取侧无锁）。</summary>
    private sealed record State(
        IReadOnlyList<ModelDefinition> Definitions,
        Dictionary<string, ModelDefinition> Lookup,
        IReadOnlyList<ModelPriceEntry> UserEntries,
        IReadOnlyList<ScopedUserPrice> ScopedUserEntries,
        IReadOnlyList<ModelPriceEntry> RemoteEntries,
        IReadOnlyList<ModelPriceEntry> SnapshotEntries,
        RemotePricingSnapshot? Remote);
}

/// <summary>
/// 带 Provider 前缀作用域的用户计价条目（P-001 T4）：<see cref="Scope"/> 是原始名最后一个 '/'
/// 之前的完整 provider 路径（小写，忽略大小写比对）；<see cref="ModelId"/> 是合约定的归一 ID。
/// 匹配在引擎侧进行（两段精确比对），条目不进全局定义表。
/// </summary>
public readonly record struct ScopedUserPrice(string Scope, string ModelId, ModelPriceEntry Entry);
