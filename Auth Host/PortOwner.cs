using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace SptAuth.Host;

/// <summary>Which process listens on a TCP port, so that an answer of another program is not taken for the own server.</summary>
internal static class PortOwner
{
    private const int ListenersWithPid = 3, IPv4 = 2, IPv6 = 23, TooSmall = 122;

    /// <summary>True: this process listens there. False: only others do. Null: nobody does, or Windows does not tell.</summary>
    public static bool? Is(int port, int pid)
    {
        var owners = Owners(port, IPv4, 24, 8, 20);
        owners.AddRange(Owners(port, IPv6, 56, 20, 52));
        return owners.Count == 0 ? null : owners.Contains(pid);
    }

    /// <summary>Rows of MIB_TCPTABLE_OWNER_PID and MIB_TCP6TABLE_OWNER_PID: their size and where port and process id stand.</summary>
    private static List<int> Owners(int port, int family, int rowSize, int portAt, int pidAt)
    {
        var result = new List<int>();
        var table = new byte[16 * 1024];
        for (int attempt = 0; attempt < 5; attempt++)
        {
            int size = table.Length;
            uint error = GetExtendedTcpTable(table, ref size, false, family, ListenersWithPid, 0);
            if (error == TooSmall) { table = new byte[size + 4096]; continue; }
            if (error != 0) return result;
            int count = BitConverter.ToInt32(table, 0);
            for (int i = 0, row = 4; i < count && row + rowSize <= table.Length; i++, row += rowSize)
                if (BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(row + portAt)) == port) result.Add(BitConverter.ToInt32(table, row + pidAt));
            return result;
        }
        return result;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(byte[] table, ref int size, bool order, int family, int tableClass, uint reserved);
}
