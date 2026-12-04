using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AvaFiles.Desktop;

// Unicode QUERY2/LIST2 from the voidtools Everything 1.4 SDK.
internal sealed class EverythingIpc : IEverythingIndex
{
    const uint WmCopyData = 0x004A;
    const uint EverythingWmIpc = 0x0400;
    const uint IsDbLoaded = 401;
    const uint Query2W = 18;
    const uint FullPathAndName = 4;
    const uint SortNameAscending = 1;
    const uint SendFlags = 0x0022; // SMTO_ABORTIFHUNG | SMTO_ERRORONEXIT
    const uint SendTimeoutMs = 250;
    const int QueryHeaderSize = 28;
    const int ReplyHeaderSize = 20;
    const int ReplyItemSize = 8;
    const int MaxReplyBytes = 16 * 1024 * 1024;
    const string TrayClass = "EVERYTHING_TASKBAR_NOTIFICATION";
    const string ReplyClass = "AvaFiles.EverythingReply";

    static readonly Lazy<nint> ReplyModule = new(RegisterReplyClass);
    static readonly WindowProc ReplyProc = OnMessage;
    static int nextReplyId;
    [ThreadStatic] static PendingReply? pending;

    sealed class PendingReply(uint id)
    {
        public uint Id { get; } = id;
        public byte[]? Data { get; set; }
        public bool Received { get; set; }
    }

    public bool IsRunning => OperatingSystem.IsWindows() && (FindWindow(TrayClass, null) != 0 || FindWindow(TrayClass + "_(1.5a)", null) != 0);

    public EverythingReply Query(string search, int maxResults, TimeSpan timeout, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            return EverythingReply.Unavailable("Everything is available on Windows");

        nint target = FindWindow(TrayClass, null);
        if (target == 0) target = FindWindow(TrayClass + "_(1.5a)", null);
        if (target == 0) return EverythingReply.Unavailable("Everything is unavailable. Start the Everything search client");

        if (SendMessageTimeout(target, EverythingWmIpc, IsDbLoaded, 0,
            SendFlags, SendTimeoutMs, out nuint loaded) == 0)
            return EverythingReply.Unavailable("Everything IPC is unavailable. Run both apps at the same privilege level");
        if (loaded == 0) return EverythingReply.Unavailable("Everything's index is loading or requires Everything 1.4.1 or later");

        token.ThrowIfCancellationRequested();
        nint module = ReplyModule.Value;
        if (module == 0) return EverythingReply.Unavailable("Everything IPC reply class could not be registered");

        nint window = CreateWindowEx(0, ReplyClass, null, 0, 0, 0, 0, 0, new nint(-3), 0, module, 0);
        if (window == 0) return EverythingReply.Unavailable("Everything IPC reply window could not be created");

        var reply = new PendingReply(unchecked((uint)Interlocked.Increment(ref nextReplyId)));
        pending = reply;
        bool sent = false;
        try
        {
            var timer = Stopwatch.StartNew();
            sent = SendQuery(target, window, reply.Id, search, maxResults);
            if (!sent) return EverythingReply.Unavailable("Everything rejected the IPC query or did not respond");

            while (!reply.Received && timer.Elapsed < timeout)
            {
                token.ThrowIfCancellationRequested();
                // PeekMessage delivers sent WM_COPYDATA messages to the window procedure.
                PeekMessage(out _, window, WmCopyData, WmCopyData, 0);
                if (!reply.Received) token.WaitHandle.WaitOne(15);
            }

            token.ThrowIfCancellationRequested();
            if (!reply.Received) return EverythingReply.Unavailable("Everything query timed out");
            return reply.Data == null
                ? EverythingReply.Unavailable("Everything returned an invalid IPC reply")
                : DecodeReply(reply.Data, maxResults);
        }
        finally
        {
            pending = null;
            // Another query to the same reply window cancels the outstanding search.
            if (sent && !reply.Received) SendQuery(target, window, reply.Id, "nothing:", 0);
            DestroyWindow(window);
        }
    }

    private static nint RegisterReplyClass()
    {
        nint instance = GetModuleHandle(null);
        var windowClass = new WindowClass
        {
            Instance = instance,
            Name = ReplyClass,
            Procedure = Marshal.GetFunctionPointerForDelegate(ReplyProc)
        };
        return RegisterClass(ref windowClass) != 0 ? instance : 0;
    }

    private static nint OnMessage(nint window, uint message, nuint sender, nint parameter)
    {
        if (message == WmCopyData && parameter != 0 && pending is { Received: false } reply)
        {
            var data = Marshal.PtrToStructure<CopyData>(parameter);
            if (data.Id == reply.Id)
            {
                reply.Received = true;
                if (data.Size is >= ReplyHeaderSize and <= MaxReplyBytes && data.Data != 0)
                {
                    reply.Data = new byte[data.Size];
                    Marshal.Copy(data.Data, reply.Data, 0, reply.Data.Length);
                }
                return 1;
            }
        }
        return DefWindowProc(window, message, sender, parameter);
    }

    private static bool SendQuery(nint target, nint window, uint id, string search, int maxResults)
    {
        var query = EncodeQuery(unchecked((uint)window), id, search, maxResults);
        var pin = GCHandle.Alloc(query, GCHandleType.Pinned);
        try
        {
            var data = new CopyData { Id = Query2W, Size = (uint)query.Length, Data = pin.AddrOfPinnedObject() };
            return SendCopyDataTimeout(target, WmCopyData, window, ref data, SendFlags, SendTimeoutMs, out nuint accepted) != 0 &&
                accepted == 1;
        }
        finally { pin.Free(); }
    }

    internal static byte[] EncodeQuery(uint window, uint id, string search, int maxResults)
    {
        var query = new byte[QueryHeaderSize + (search.Length + 1) * sizeof(char)];
        BinaryPrimitives.WriteUInt32LittleEndian(query, window);
        BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(4), id);
        // Search flags and the result offset are zero.
        BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(16), (uint)maxResults);
        BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(20), FullPathAndName);
        BinaryPrimitives.WriteUInt32LittleEndian(query.AsSpan(24), SortNameAscending);
        Encoding.Unicode.GetBytes(search, query.AsSpan(QueryHeaderSize));
        return query;
    }

    internal static EverythingReply DecodeReply(ReadOnlySpan<byte> data, int maxResults)
    {
        var invalid = EverythingReply.Unavailable("Everything returned an invalid IPC reply");
        if (data.Length < ReplyHeaderSize) return invalid;
        uint total = BinaryPrimitives.ReadUInt32LittleEndian(data);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        if (count > total || count > maxResults || count > (data.Length - ReplyHeaderSize) / ReplyItemSize ||
            (count != 0 && flags != FullPathAndName))
            return invalid;

        int itemsEnd = ReplyHeaderSize + (int)count * ReplyItemSize;
        var paths = new string[count];
        for (int i = 0; i < paths.Length; i++)
        {
            int item = ReplyHeaderSize + i * ReplyItemSize;
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data[(item + 4)..]);
            if (offset < itemsEnd || offset > data.Length - sizeof(uint) - sizeof(char)) return invalid;

            var value = data[((int)offset + sizeof(uint))..];
            uint chars = BinaryPrimitives.ReadUInt32LittleEndian(data[(int)offset..]);
            if (chars > (value.Length - sizeof(char)) / sizeof(char)) return invalid;
            int bytes = (int)chars * sizeof(char);
            if (BinaryPrimitives.ReadUInt16LittleEndian(value[bytes..]) != 0) return invalid;
            paths[i] = Encoding.Unicode.GetString(value[..bytes]);
            if (paths[i].Contains('\0')) return invalid;
        }
        return new EverythingReply(paths, Capped: total > count);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CopyData
    {
        public nuint Id;
        public uint Size;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WindowClass
    {
        public uint Style;
        public nint Procedure;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate nint WindowProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll", EntryPoint = "RegisterClassW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern ushort RegisterClass(ref WindowClass windowClass);

    [DllImport("user32.dll", EntryPoint = "FindWindowW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint FindWindow(string className, string? windowName);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint CreateWindowEx(uint exStyle, string className, string? windowName, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", ExactSpelling = true)]
    static extern nint DefWindowProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "PeekMessageW", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    static extern nint SendMessageTimeout(nint window, uint message, nuint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    static extern nint SendCopyDataTimeout(nint window, uint message, nint wParam, ref CopyData data,
        uint flags, uint timeout, out nuint result);
}
