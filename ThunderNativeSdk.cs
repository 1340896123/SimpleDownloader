using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SimpleDownloader;

// ABI verified against the local x64 SDK (2026-01-25). This is different from Xunlei.Open.DlSdk.
// Keep the version check: newer SDKs can change these packed native structures.
internal sealed class ThunderNativeSdk : IDisposable
{
    private const string SupportedHash = "B75A3636565CA1846025408BB7C85FCCE208074C7C4D99D29779D36D773DF981";
    private readonly IntPtr library;
    private readonly TaskAction stop;
    private readonly TaskAction delete;
    private readonly Uninitialize uninitialize;
    private readonly CreateMagnet createMagnet;
    private readonly CreateBt createBt;
    private readonly TaskAction start;
    private readonly Query query;
    private readonly CreateP2sp createP2sp;
    private readonly QueryFlow queryFlow;
    private readonly FreeFlow freeFlow;
    private readonly AddHeader addHeader;
    private readonly SetIndexUrl setIndexUrl;
    private bool initialized;

    [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Ansi)]
    private struct InitOptions
    {
        public uint Size;
        public uint Flags;
        public ushort Port;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 30)] public byte[] PeerId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 916)]
    internal struct TaskInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint State;
        [FieldOffset(8)] public uint Error;
        [FieldOffset(12)] public ulong Total;
        [FieldOffset(20)] public ulong Downloaded;
        [FieldOffset(44)] public uint Sources;
        [FieldOffset(48)] public uint Peers;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Initialize([MarshalAs(UnmanagedType.LPUTF8Str)] string configDirectory, ref InitOptions options);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Uninitialize();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int TaskAction(uint task);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int CreateMagnet(string magnet, string torrentPath, out uint task);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int CreateBt(string torrent, string directory, [MarshalAs(UnmanagedType.LPStr)] string selection, out uint task);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Query(uint task, ref TaskInfo info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int CreateP2sp(string url, string referrer, string cookies, string directory, string fileName, out uint task);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int QueryFlow(uint task, int index, out IntPtr flow);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FreeFlow(IntPtr flow);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int AddHeader(uint task, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private delegate int SetIndexUrl(uint task, string url, uint length);
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct FlowHeader { public uint Size; public ulong Count; public IntPtr Groups; public ulong Reserved1, Reserved2; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct FlowGroup { public uint Size, Type; public ulong Count; public IntPtr Items; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct FlowItem { public uint Size, Flags; public ulong Bytes; }
    internal readonly record struct Traffic(ulong P2P, ulong Other);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

    public ThunderNativeSdk(string runtimeDirectory, string configDirectory)
    {
        string path = Path.Combine(runtimeDirectory, "DownloadSDK.dll");
        if (!File.Exists(path)) throw new FileNotFoundException("缺少迅雷运行库，请保留程序旁的 engine\\thunder 目录。", path);
        if (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) != SupportedHash)
            throw new InvalidOperationException("迅雷运行库版本不匹配，请使用本程序构建时的 SDK。");
        Directory.CreateDirectory(configDirectory);
        if (Encoding.UTF8.GetByteCount(configDirectory) > 100) throw new InvalidOperationException("迅雷配置目录过长。");
        library = LoadLibraryEx(path, IntPtr.Zero, 0x1100); // DLL_LOAD_DIR | DEFAULT_DIRS
        if (library == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "无法加载迅雷引擎或依赖库。");
        try
        {
            start = Bind<TaskAction>("XL_StartTask"); stop = Bind<TaskAction>("XL_StopTask"); delete = Bind<TaskAction>("XL_DeleteTask");
            uninitialize = Bind<Uninitialize>("XL_UnInit"); query = Bind<Query>("XL_QueryTaskInfo");
            createMagnet = Bind<CreateMagnet>("XL_CreateMagnetTask"); createBt = Bind<CreateBt>("XL_CreateBTTask");
            createP2sp = Bind<CreateP2sp>("XL_CreateP2spTask");
            queryFlow = Bind<QueryFlow>("XL_QueryTaskFlow"); freeFlow = Bind<FreeFlow>("XL_FreeTaskFlow");
            addHeader = Bind<AddHeader>("XL_AddHttpHeaderField"); setIndexUrl = Bind<SetIndexUrl>("XL_SetP2SPTaskIdxURL");
            var options = new InitOptions { Size = 40, Flags = 1, PeerId = new byte[30] };
            Check(Bind<Initialize>("XL_Init")(configDirectory, ref options), "初始化引擎");
            initialized = true;
        }
        catch { NativeLibrary.Free(library); throw; }
    }

    private T Bind<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
    internal static void Check(int result, string operation) { if (result != 0) throw new InvalidOperationException($"迅雷{operation}失败（{result}）。"); }
    public uint CreateMagnetTask(string magnet, string torrent) { Check(createMagnet(magnet, torrent, out uint task), "创建磁力任务"); return task; }
    public uint CreateBtTask(string torrent, string directory) { Check(createBt(torrent, directory, "", out uint task), "创建 BT 任务"); return task; }
    public uint CreateFileTask(string url, string directory, string fileName)
    {
        Check(createP2sp(url, "", "", directory, fileName, out uint task), "创建文件任务");
        return task;
    }
    public void SetProxySource(uint task, string originalUrl, string token)
    {
        Check(setIndexUrl(task, originalUrl, (uint)originalUrl.Length), "设置资源索引");
        Check(addHeader(task, "Authorization", "Bearer " + token), "设置代理请求");
    }
    public Traffic? GetTraffic(uint task)
    {
        int result = queryFlow(task, -1, out var pointer); // -1 is the aggregate, including all BT files.
        try
        {
            if (result != 0 || pointer == IntPtr.Zero) return null;
            var header = Marshal.PtrToStructure<FlowHeader>(pointer);
            if (header.Size != 36 || header.Count > 65536) return null;
            ulong p2p = 0, other = 0;
            for (ulong i = 0; i < header.Count; i++)
            {
                var group = Marshal.PtrToStructure<FlowGroup>(IntPtr.Add(header.Groups, checked((int)i * 24)));
                if (group.Count > 65536) return null;
                for (ulong j = 0; j < group.Count; j++)
                {
                    var item = Marshal.PtrToStructure<FlowItem>(IntPtr.Add(group.Items, checked((int)j * 16)));
                    // Native peer resource families: Xunlei P2P (sub_18016A4F0), BT and eMule
                    // (sub_18016CA00). HTTP origin and P2S/CDN flags are excluded.
                    if ((item.Flags & 0xE40000) != 0) p2p = checked(p2p + item.Bytes);
                    else other = checked(other + item.Bytes);
                }
            }
            return new(p2p, other);
        }
        finally { if (pointer != IntPtr.Zero) freeFlow(pointer); }
    }
    public void Start(uint task) => Check(start(task), "启动任务");
    public TaskInfo GetInfo(uint task) { var info = new TaskInfo { Size = 916 }; Check(query(task, ref info), "查询进度"); return info; }
    public void Release(uint task) { if (task != 0) { stop(task); delete(task); } }
    public void Dispose()
    {
        // The process owns the DLL until exit: XL_UnInit can leave native callback threads unwinding.
        if (initialized) { initialized = false; uninitialize(); }
    }
}
