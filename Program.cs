namespace SimpleDownloader;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--thunder-worker") return ThunderDownload.RunWorker();
        if (!args.Contains("--rpc")) return 1;
        return BackendContext.Run(() => BackendHost.RunAsync(args));
    }
}
