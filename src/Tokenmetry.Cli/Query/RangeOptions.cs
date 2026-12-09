namespace Tokenmetry.Cli.Query;

using System.Globalization;
using Tokenmetry.Core.Models;

/// <summary>
/// 查询范围与维度过滤（设计 §7.2）：<c>--today</c> / <c>--days N</c>（默认 7）/ <c>--from+--to</c> /
/// <c>--all</c> 四选一；<c>--agent/--model/--project/--host/--device</c> 进 filter。
/// 只解析、不校验命令专属选项（各命令自己 EnsureOnly）。
/// </summary>
public static class RangeOptions
{
    public static UsageQueryFilter BuildFilter(CliArguments args, DateOnly today, string? deviceId)
    {
        var modes = 0;
        if (args.Has("today"))
        {
            modes++;
        }

        if (args.Has("days"))
        {
            modes++;
        }

        if (args.Has("from") || args.Has("to"))
        {
            modes++;
            if (!args.Has("from") || !args.Has("to"))
            {
                throw new CliUsageException("--from and --to must be used together.");
            }
        }

        if (args.Has("all"))
        {
            modes++;
        }

        if (modes > 1)
        {
            throw new CliUsageException("Use only one of --today, --days, --from/--to, --all.");
        }

        string? fromDay;
        string? toDay;
        if (args.Has("all"))
        {
            fromDay = null;
            toDay = null;
        }
        else if (args.Has("from"))
        {
            var from = ParseDay("from", args.Get("from")!);
            var to = ParseDay("to", args.Get("to")!);
            if (from > to)
            {
                throw new CliUsageException("--from must not be after --to.");
            }

            fromDay = UsageQueryFilter.FormatDay(from);
            toDay = UsageQueryFilter.FormatDay(to);
        }
        else
        {
            var days = args.Has("days") ? args.GetInt("days", 7) : 7;
            if (days < 1)
            {
                throw new CliUsageException("--days must be an integer >= 1.");
            }

            fromDay = UsageQueryFilter.FormatDay(today.AddDays(-(days - 1)));
            toDay = UsageQueryFilter.FormatDay(today);
        }

        return BuildFilter(args, fromDay, toDay, deviceId);
    }

    public static UsageQueryFilter BuildTodayFilter(CliArguments args, DateOnly today, string? deviceId)
    {
        var day = UsageQueryFilter.FormatDay(today);
        return BuildFilter(args, day, day, deviceId);
    }

    private static UsageQueryFilter BuildFilter(
        CliArguments args, string? fromDay, string? toDay, string? deviceId) =>
        new()
        {
            FromDay = fromDay,
            ToDay = toDay,
            Agent = BlankToNull(args.Get("agent")),
            Model = BlankToNull(args.Get("model")),
            Project = BlankToNull(args.Get("project")),
            Host = args.Has("host") ? args.Get("host") : null,
            Device = deviceId,
        };

    private static DateOnly ParseDay(string option, string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw new CliUsageException($"--{option} must be yyyy-MM-dd.");

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
