using System.Text.Json;
using StreamJsonRpc;

namespace SimpleDownloader;

internal static class BackendHost
{
    internal static async Task RunAsync(string[] args)
    {
        var formatter = new SystemTextJsonFormatter();
        formatter.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        using var handler = new NewLineDelimitedMessageHandler(Console.OpenStandardOutput(), Console.OpenStandardInput(), formatter)
        { NewLine = NewLineDelimitedMessageHandler.NewLineStyle.Lf };
        using var rpc = new JsonRpc(handler) { SynchronizationContext = SynchronizationContext.Current };
        using var lifetime = new CancellationTokenSource();
        rpc.Disconnected += (_, _) => lifetime.Cancel();
        int dataIndex = Array.IndexOf(args, "--data-directory");
        string data = dataIndex >= 0 && dataIndex + 1 < args.Length ? Path.GetFullPath(args[dataIndex + 1]) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader");
        using var service = new DownloadService(data, rpc, lifetime.Token,
            proxyPath: dataIndex >= 0 ? Path.Combine(data, "proxy.json") : null);
        rpc.AddLocalRpcTarget(service);
        rpc.StartListening();
        try { await rpc.Completion; }
        catch (Exception) when (lifetime.IsCancellationRequested) { }
        finally { lifetime.Cancel(); await service.ShutdownAsync(); }
    }
}
