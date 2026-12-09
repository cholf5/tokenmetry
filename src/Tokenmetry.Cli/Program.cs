namespace Tokenmetry.Cli;

public static class Program
{
    public static Task<int> Main(string[] args) =>
        new CliApplication(Console.Out, Console.Error, new CliEnvironment()).RunAsync(args, CancellationToken.None);
}
