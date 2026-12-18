namespace DevMaster.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var provider = CliRunner.BuildServiceProvider();
        return await CliRunner.ExecuteAsync(args, provider, Console.Out, Console.Error).ConfigureAwait(false);
    }
}
