namespace Tokenmetry.Cli.Systemd;

using System.Text;

/// <summary>systemd user unit 文本（设计 §9.2）；dry-run 与真实安装共用这一处。</summary>
public static class SystemdUnitBuilder
{
    public static string Build(string executablePath, string? dataDir)
    {
        var builder = new StringBuilder();
        builder.AppendLine("[Unit]");
        builder.AppendLine("Description=Tokenmetry usage collector");
        builder.AppendLine("After=network-online.target");
        builder.AppendLine("Wants=network-online.target");
        builder.AppendLine();
        builder.AppendLine("[Service]");
        builder.AppendLine("Type=simple");
        builder.AppendLine($"ExecStart={Quote(executablePath)} daemon --foreground");
        builder.AppendLine("Restart=on-failure");
        builder.AppendLine("RestartSec=10");
        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            builder.AppendLine($"Environment=TOKENMETRY_DATA_DIR={dataDir}");
        }

        builder.AppendLine();
        builder.AppendLine("[Install]");
        builder.AppendLine("WantedBy=default.target");
        return builder.ToString();
    }

    private static string Quote(string path) =>
        path.Contains(' ') || path.Contains('"')
            ? $"\"{path.Replace("\"", "\\\"")}\""
            : path;
}
