namespace Tokenmetry.Cli;

/// <summary>命令行的用法错误（退出码 2）；运行期错误用普通异常（退出码 1）。</summary>
public sealed class CliUsageException(string message) : Exception(message);
