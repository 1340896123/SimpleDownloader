using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Xunlei.XlDl;

namespace SimpleDownloader;

internal readonly record struct ThunderProgress(ulong Downloaded, ulong Total, ulong Speed, ulong? P2PBytes, byte State);

internal static class ThunderOpenDownload
{
    private static readonly object ResolverLock = new();
    private static IntPtr nativeLibrary;

    [StructLayout(LayoutKind.Sequential)]
    private struct Traffic
    {
        public ulong Origin;
        public ulong P2P;
        public ulong P2S;
        public ulong Dcdn;
    }

    [DllImport("dk", EntryPoint = "xl_dl_get_task_info", CallingConvention = CallingConvention.Cdecl)]
    private static extern int GetTaskInfo(ulong taskId, [MarshalAs(UnmanagedType.LPStr)] string name, ref Traffic traffic, ref uint length);

    private static void EnsureResolver()
    {
        lock (ResolverLock)
        {
            if (nativeLibrary != IntPtr.Zero) return;
            using var resource = typeof(ThunderOpenDownload).Assembly.GetManifestResourceStream("xunlei-open-dk.dll")
                ?? throw new InvalidOperationException("未找到迅雷开放 SDK 运行库。");
            using var contents = new MemoryStream();
            resource.CopyTo(contents);
            byte[] bytes = contents.ToArray();
            byte[] hash = SHA256.HashData(bytes);
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "ThunderOpenSdk", Convert.ToHexString(hash));
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "dk.dll");
            if (!File.Exists(path) || !SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(hash)) File.WriteAllBytes(path, bytes);
            nativeLibrary = NativeLibrary.Load(path);
            NativeLibrary.SetDllImportResolver(typeof(XLDownloadAPI).Assembly, Resolve);
            NativeLibrary.SetDllImportResolver(typeof(ThunderOpenDownload).Assembly, Resolve);
        }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) =>
        name == "dk" ? nativeLibrary : IntPtr.Zero;

    public static Task<ThunderProgress> RunAsync(string appId, string loginToken, string url, string directory, string fileName,
        IProgress<ThunderProgress> progress, CancellationToken cancellationToken) => Task.Run(() =>
    {
        EnsureResolver();
        using var sdk = new XLDownloadAPI();
        string config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SimpleDownloader", "ThunderOpenSdk");
        Directory.CreateDirectory(config);
        int result = sdk.Initialize(appId, "1.0.0", config, saveTasks: false);
        if (result != XLConstants.ErrorSuccess) throw new InvalidOperationException($"迅雷 SDK 初始化失败（{result}）。");
        cancellationToken.ThrowIfCancellationRequested();
        var login = sdk.Login(loginToken);
        if (login.Result != XLConstants.ErrorSuccess) throw new InvalidOperationException($"迅雷 SDK 登录失败（{login.Result}）。请检查 App ID 和登录 token。");
        cancellationToken.ThrowIfCancellationRequested();
        var created = sdk.CreateP2spTask(url, directory, fileName);
        if (created.Result != XLConstants.ErrorSuccess) throw new InvalidOperationException($"创建迅雷任务失败（{created.Result}）。");
        bool started = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            result = sdk.StartTask(created.TaskId);
            if (result != XLConstants.ErrorSuccess) throw new InvalidOperationException($"启动迅雷任务失败（{result}）。");
            started = true;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var state = sdk.GetTaskState(created.TaskId);
                if (state.Result != XLConstants.ErrorSuccess) throw new InvalidOperationException($"查询迅雷任务失败（{state.Result}）。");
                var traffic = new Traffic();
                uint length = (uint)Marshal.SizeOf<Traffic>();
                ulong? p2p = GetTaskInfo(created.TaskId, "traffic", ref traffic, ref length) == 0 && length >= (uint)Marshal.SizeOf<Traffic>() ? traffic.P2P : null;
                var current = new ThunderProgress(state.State.DownloadedSize, state.State.TotalSize, state.State.Speed, p2p, state.State.StateCode);
                progress.Report(current);
                if (state.State.StateCode == XLConstants.TaskStatusSucceeded) return current;
                if (state.State.StateCode == XLConstants.TaskStatusFailed) throw new InvalidOperationException($"迅雷任务失败（{state.State.TaskErrorCode}，令牌错误 {state.State.TaskTokenError}）。");
                if (state.State.StateCode == XLConstants.TaskStatusStopped) throw new InvalidOperationException("迅雷任务已停止。");
                if (cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(1))) cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            if (started && cancellationToken.IsCancellationRequested) sdk.StopTask(created.TaskId);
        }
    }, cancellationToken);
}
