namespace Tokenmetry.Cli;

/// <summary>
/// 手写参数解析（不引第三方包，AOT/裁剪友好）：命令后的 <c>--key value</c> / <c>--key=value</c> /
/// 纯 flag 三种形式；选项名不带前导 <c>--</c>。位置参数保留给 <c>config get &lt;key&gt;</c> 一类命令。
/// </summary>
public sealed class CliArguments
{
    private static readonly string[] GlobalOptions = ["data-dir", "json", "help", "version"];

    private readonly Dictionary<string, string> _options;

    private CliArguments(string command, IReadOnlyList<string> positionals, Dictionary<string, string> options)
    {
        Command = command;
        Positionals = positionals;
        _options = options;
    }

    public string Command { get; }

    public IReadOnlyList<string> Positionals { get; }

    public static CliArguments Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Length == 0)
        {
            throw new CliUsageException("Missing command. Run 'tkm help'.");
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var positionals = new List<string>();
        string? command = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg == "--")
            {
                for (i++; i < args.Length; i++)
                {
                    if (command is null)
                    {
                        command = args[i];
                    }
                    else
                    {
                        positionals.Add(args[i]);
                    }
                }

                break;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal) && arg.Length > 2)
            {
                var body = arg[2..];
                var equals = body.IndexOf('=');
                string key;
                string value;
                if (equals >= 0)
                {
                    key = body[..equals];
                    value = body[(equals + 1)..];
                }
                else
                {
                    key = body;
                    // 后随 token 不是选项时才当作值；命令内 flag 可安全收尾或跟下一个选项。
                    value = i + 1 < args.Length && !args[i + 1].StartsWith('-', StringComparison.Ordinal)
                        ? args[++i]
                        : string.Empty;
                }

                if (key.Length == 0)
                {
                    throw new CliUsageException("Empty option name.");
                }

                options[key] = value;
                continue;
            }

            if (arg.StartsWith('-', StringComparison.Ordinal) && arg.Length > 1)
            {
                options[arg[1..]] = string.Empty;
                continue;
            }

            if (command is null)
            {
                command = arg;
            }
            else
            {
                positionals.Add(arg);
            }
        }

        if (string.IsNullOrEmpty(command))
        {
            // --help / --version 可以单独出现；其余情况缺少命令就是用法错误。
            if (!options.ContainsKey("help") && !options.ContainsKey("version"))
            {
                throw new CliUsageException("Missing command. Run 'tkm help'.");
            }

            command = string.Empty;
        }

        return new CliArguments(command, positionals, options);
    }

    public bool Has(string name) => _options.ContainsKey(Normalize(name));

    public string? Get(string name) => _options.TryGetValue(Normalize(name), out var value) ? value : null;

    public bool GetFlag(string name) =>
        _options.TryGetValue(Normalize(name), out var value)
        && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);

    public string GetRequired(string name)
    {
        var value = Get(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new CliUsageException($"Missing required option --{Normalize(name)}.");
        }

        return value;
    }

    public int GetInt(string name, int defaultValue)
    {
        var value = Get(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            throw new CliUsageException($"Option --{Normalize(name)} must be an integer.");
        }

        return parsed;
    }

    /// <summary>拒绝命令不认识的选项；全局选项（data-dir/json/help/version）永远允许。</summary>
    public void EnsureOnly(params string[] allowed)
    {
        var allowedSet = new HashSet<string>(GlobalOptions, StringComparer.Ordinal);
        foreach (var option in allowed)
        {
            allowedSet.Add(Normalize(option));
        }

        foreach (var key in _options.Keys)
        {
            if (!allowedSet.Contains(key))
            {
                throw new CliUsageException($"Unknown option --{key}.");
            }
        }
    }

    private static string Normalize(string name) =>
        name.StartsWith("--", StringComparison.Ordinal) ? name[2..] : name;
}
