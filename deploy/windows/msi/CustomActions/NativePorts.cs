using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Huherko.FakeSmtp.MsiActions
{
    /// <summary>iphlpapi/kernel32: który proces nasłuchuje na porcie TCP i skąd został uruchomiony.</summary>
    internal static class NativePorts
    {
        private const int AfInet = 2;
        private const int AfInet6 = 23;
        private const int TcpTableOwnerPidListener = 3;
        private const uint ProcessQueryLimitedInformation = 0x1000;

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, int reserved);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>PID procesu nasłuchującego na porcie (IPv4 albo IPv6) albo 0.</summary>
        public static int FindListenerPid(int port)
        {
            foreach (int af in new[] { AfInet, AfInet6 })
            {
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, TcpTableOwnerPidListener, 0);
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    uint rc = GetExtendedTcpTable(buffer, ref size, false, af, TcpTableOwnerPidListener, 0);
                    if (rc != 0) throw new Win32Exception((int)rc);
                    int count = Marshal.ReadInt32(buffer);
                    // IPv4: MIB_TCPROW_OWNER_PID = 6 x DWORD (state, addr, port, remAddr, remPort, pid).
                    // IPv6: MIB_TCP6ROW_OWNER_PID = 16 + 4 + 16 + 4 + 4 + 4 + 4 = 52 bajty (port @20, pid @48).
                    int rowSize = af == AfInet ? 24 : 52;
                    int portOffset = af == AfInet ? 8 : 20;
                    int pidOffset = af == AfInet ? 20 : 48;
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr row = IntPtr.Add(buffer, 4 + i * rowSize);
                        int raw = Marshal.ReadInt32(row, portOffset);
                        int rowPort = ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);
                        if (rowPort == port) return Marshal.ReadInt32(row, pidOffset);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            return 0;
        }

        /// <summary>Pełna ścieżka pliku exe procesu albo null (brak uprawnień, proces systemowy).</summary>
        public static string GetProcessPath(int pid)
        {
            IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally
            {
                CloseHandle(h);
            }
        }
    }
}
