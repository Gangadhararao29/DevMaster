using DevMaster.Core.Common;

namespace DevMaster.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.WriteLine($"{DevMasterInfo.ProductName} CLI v{DevMasterInfo.Version}");
        return 0;
    }
}
