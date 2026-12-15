using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MasterDeploy.Windows;

internal sealed class PhysicalIdentityContinuity : IDisposable
{
    private readonly CancellationTokenSource disconnected = new();
    private string? loss;

    internal CancellationToken Token => disconnected.Token;
    internal string? LossReason => Volatile.Read(ref loss);

    internal void Invalidate(string reason = "Sessão encerrada")
    {
        if (Interlocked.CompareExchange(ref loss, reason, null) is null)
            disconnected.Cancel();
    }

    public void Dispose() => disconnected.Dispose();

    internal void Demand()
    {
        if (LossReason is { } reason)
            throw new IOException($"A sessão perdeu o SSD original. Motivo registrado: {reason}. Inicie uma nova autorização.");
    }

    internal void Match(PhysicalMediaIdentity expected, PhysicalMediaIdentity? current)
    {
        if (expected != current)
            Invalidate("A consulta no handle deixou de confirmar a identidade nativa");
        Demand();
    }
}

internal sealed class DiskRemovalMonitor : IDisposable
{
    private readonly SafeFileHandle handle;
    private readonly PhysicalIdentityContinuity continuity;
    private readonly NotificationCallback callback;
    private nint registration;

    internal DiskRemovalMonitor(SafeFileHandle handle, PhysicalIdentityContinuity continuity)
    {
        this.handle = handle;
        this.continuity = continuity;
        callback = OnNotification;
        var filter = new NotificationFilter
        {
            Size = Marshal.SizeOf<NotificationFilter>(),
            Type = 1,
            Handle = handle.DangerousGetHandle()
        };
        if (CM_Register_Notification(ref filter, 0, callback, out registration) is var status && status != 0)
            throw new IOException($"O Windows não habilitou o monitor de remoção do SSD. Código {status}.");
    }

    private uint OnNotification(nint registration, nint context, uint action, nint data, uint bytes)
    {
        if (action is >= 2 and <= 5) // QueryRemove, QueryRemoveFailed, RemovePending, RemoveComplete.
        {
            continuity.Invalidate($"Notificação de remoção do Windows ({action})");
            handle.Dispose();
        }
        return 0;
    }

    public void Dispose()
    {
        var registered = Interlocked.Exchange(ref registration, 0);
        if (registered != 0)
            CM_Unregister_Notification(registered);
        GC.KeepAlive(callback);
    }

    [StructLayout(LayoutKind.Explicit, Size = 416)]
    private struct NotificationFilter
    {
        [FieldOffset(0)] public int Size;
        [FieldOffset(8)] public int Type;
        [FieldOffset(16)] public nint Handle;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint NotificationCallback(nint registration, nint context, uint action, nint data, uint bytes);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Register_Notification(ref NotificationFilter filter, nint context,
        NotificationCallback callback, out nint registration);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Unregister_Notification(nint registration);
}
