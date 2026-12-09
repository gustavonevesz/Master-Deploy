using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace MasterDeploy.Desktop;

internal sealed class DiskNotifications : IDisposable
{
    private const int DeviceChange = 0x0219;
    private const int DeviceArrival = 0x8000;
    private const int DeviceRemoveComplete = 0x8004;
    private const int DeviceInterface = 5;
    private static readonly Guid DiskInterface = new("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
    private readonly HwndSource source;
    private readonly Action<bool> onChange;
    private nint registration;

    public DiskNotifications(HwndSource source, Action<bool> onChange)
    {
        this.source = source;
        this.onChange = onChange;
        var filter = new InterfaceFilter
        {
            Header = new InterfaceHeader { Size = Marshal.SizeOf<InterfaceFilter>(), DeviceType = DeviceInterface, ClassGuid = DiskInterface }
        };
        registration = RegisterDeviceNotificationW(source.Handle, ref filter, 0);
        if (registration != 0)
            source.AddHook(OnMessage);
    }

    public bool IsRegistered => registration != 0;

    private nint OnMessage(nint hwnd, int message, nint eventType, nint data, ref bool handled)
    {
        if (message == DeviceChange && (eventType == DeviceArrival || eventType == DeviceRemoveComplete) &&
            data != 0 && Marshal.ReadInt32(data) >= Marshal.SizeOf<InterfaceHeader>() &&
            Marshal.ReadInt32(data, sizeof(int)) == DeviceInterface &&
            Marshal.PtrToStructure<InterfaceHeader>(data).ClassGuid == DiskInterface)
        {
            onChange(eventType == DeviceArrival);
        }

        return 0;
    }

    public void Dispose()
    {
        if (registration == 0)
            return;

        if (!source.IsDisposed)
            source.RemoveHook(OnMessage);
        UnregisterDeviceNotification(registration);
        registration = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceFilter
    {
        public InterfaceHeader Header;
        public ushort Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InterfaceHeader
    {
        public int Size;
        public int DeviceType;
        public int Reserved;
        public Guid ClassGuid;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint RegisterDeviceNotificationW(nint recipient, ref InterfaceFilter filter, int flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterDeviceNotification(nint handle);
}
