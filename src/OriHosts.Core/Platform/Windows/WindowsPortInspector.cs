using System.Buffers.Binary;
using System.Net;
using System.Runtime.Versioning;

namespace OriHosts.Platform.Windows;

/// <summary>Lists listening TCP ports with their owning process, for IPv4 and IPv6. Needs no admin rights.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsPortInspector : IPortInspector
{
    private const int Row4Size = 24;   // state, local address, local port, remote address, remote port, pid
    private const int Row6Size = 56;   // local address[16], scope, local port, remote address[16], scope, remote port, state, pid

    public IReadOnlyList<Listener> Listeners()
    {
        var found = new HashSet<Listener>();
        foreach (ReadOnlyMemory<byte> row in Rows(NativeMethods.AfInet, Row4Size)) {
            string address = new IPAddress(row.Span.Slice(4, 4)).ToString();
            found.Add(new Listener(BitConverter.ToInt32(row.Span[20..]), Port(row.Span[8..]), address));
        }

        foreach (ReadOnlyMemory<byte> row in Rows(NativeMethods.AfInet6, Row6Size)) {
            string address = new IPAddress(row.Span[..16]).ToString();
            found.Add(new Listener(BitConverter.ToInt32(row.Span[52..]), Port(row.Span[20..]), address));
        }

        return [.. found];
    }

    // The port sits in the first two bytes, in network order.
    private static int Port(ReadOnlySpan<byte> field) => BinaryPrimitives.ReadUInt16BigEndian(field);

    private static List<ReadOnlyMemory<byte>> Rows(int family, int rowSize)
    {
        var rows = new List<ReadOnlyMemory<byte>>();
        uint size = 0;
        NativeMethods.GetExtendedTcpTable(null, ref size, false, family, NativeMethods.TcpTableOwnerPidListener, 0);
        for (int attempt = 0; attempt < 4 && size > 0; attempt++) {
            byte[] buffer = new byte[size];
            uint result;
            fixed (byte* p = buffer) {
                result = NativeMethods.GetExtendedTcpTable(p, ref size, false, family, NativeMethods.TcpTableOwnerPidListener, 0);
            }

            if (result == NativeMethods.ErrorInsufficientBuffer) {
                continue;   // the table grew between the two calls
            }

            if (result != 0) {
                break;
            }

            int count = BitConverter.ToInt32(buffer, 0);
            for (int i = 0; i < count; i++) {
                rows.Add(buffer.AsMemory(4 + (i * rowSize), rowSize));
            }

            break;
        }

        return rows;
    }
}
