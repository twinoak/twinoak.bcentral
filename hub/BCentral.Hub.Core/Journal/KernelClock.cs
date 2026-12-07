using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace BCentral.Hub.Core.Journal;

// Whether the host's clock is synchronised, read from the kernel (P5-04): what
// `timedatectl show -p NTPSynchronized` prints, without systemd — timedated answers that
// property from adjtimex(2), and so does this. The hub's container has no D-Bus and no chronyc;
// it shares its host's kernel, and the kernel's clock state is the host's: chrony or
// systemd-timesyncd on the host clears STA_UNSYNC while it disciplines the clock, and the kernel
// sets it again (and lets maxerror grow to 16 s) when nobody does.
//
// The call is the read-only form (modes = 0), which needs no capability and is in Docker's
// default seccomp profile.
public static class KernelClock
{
    // struct timex on 64-bit Linux (x86-64 and arm64; <sys/timex.h>), the fields read here:
    //   0   unsigned int modes   (0: read only)
    //   24  long maxerror        (microseconds)
    //   40  int status           (STA_* bits)
    // The struct is 208 bytes; the buffer is larger than any layout.
    private const int TimexBufferSize = 256;
    private const int MaxErrorOffset = 24;
    private const int StatusOffset = 40;

    // STA_UNSYNC: the clock is not synchronised.
    public const int StaUnsync = 0x0040;

    // The kernel's own bound: at 16 s of maximum error it declares the clock unsynchronised.
    public const long MaxErrorLimitMicroseconds = 16_000_000;

    // True: synchronised. False: not. Null: this host cannot say — not Linux, not 64-bit, or
    // the call was refused; the hub's clockTrust is then `unknown`, as before.
    public static bool? Synchronised()
    {
        if (!OperatingSystem.IsLinux() || IntPtr.Size != 8)
        {
            return null;
        }
        var buffer = new byte[TimexBufferSize];
        int state;
        try
        {
            state = adjtimex(buffer);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
        if (state < 0)
        {
            return null;
        }
        return Judge(BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(StatusOffset)), BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(MaxErrorOffset)));
    }

    // The rule, apart from the call: no STA_UNSYNC, and the maximum error under the kernel's 16 s.
    public static bool Judge(int status, long maxErrorMicroseconds)
    {
        return (status & StaUnsync) == 0 && maxErrorMicroseconds < MaxErrorLimitMicroseconds;
    }

#pragma warning disable SYSLIB1054 // A byte buffer in, an int out: no marshalling to generate.
    [DllImport("libc", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int adjtimex(byte[] buffer);
#pragma warning restore SYSLIB1054
}
