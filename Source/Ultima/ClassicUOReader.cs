using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ultima
{
	/// <summary>
	///     Reads the player location from a 64-bit ClassicUO (NativeAOT) process.
	///     ClassicUO stores the player position in a packed structure whose layout
	///     was validated by movement diffing: a ushort graphic (400-411 for a human
	///     body, 0x3E9-0x3EB mounted), followed by two bytes, a ushort 1, then
	///     ushort X, ushort Y and a sbyte Z, followed by the stable byte pattern
	///     00 00 FF 00 FF 01 00 01. Once the X address is found it is locked and
	///     read directly on subsequent calls.
	/// </summary>
	public static class ClassicUOReader
	{
		[StructLayout(LayoutKind.Sequential)]
		private struct MBI64
		{
			public IntPtr BaseAddress;
			public IntPtr AllocationBase;
			public uint AllocationProtect;
			public ulong RegionSize;
			public uint State;
			public uint Protect;
			public uint Type;
			public uint Padding;
		}

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool CloseHandle(IntPtr hObject);

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern UIntPtr VirtualQueryEx(IntPtr hProcess, UIntPtr lpAddress, out MBI64 lpBuffer, UIntPtr dwLength);

		[DllImport("kernel32.dll", SetLastError = true)]
		private static extern bool ReadProcessMemory(IntPtr hProcess, UIntPtr lpBaseAddress, byte[] lpBuffer, UIntPtr dwSize, out UIntPtr lpNumberOfBytesRead);

		private const uint PROCESS_VM_READ = 0x0010;
		private const uint PROCESS_QUERY_INFORMATION = 0x0400;

		private static IntPtr m_Handle;
		private static int m_Pid;
		private static ulong m_XAddress;
		private static int m_LastX = -1;
		private static int m_LastY = -1;
		private static int m_LastZ;

		public static bool IsClassicUO
		{
			get
			{
				try
				{
					return Process.GetProcessesByName("ClassicUO").Length > 0;
				}
				catch
				{
					return false;
				}
			}
		}

		public static bool Locked => m_XAddress != 0;

		public static void Reset()
		{
			m_XAddress = 0;
			m_LastX = -1;
			m_LastY = -1;
		}

		private static IntPtr Open()
		{
			if (m_Handle != IntPtr.Zero && m_Pid != 0)
			{
				try
				{
					_ = Process.GetProcessById(m_Pid);
					return m_Handle;
				}
				catch
				{
					_ = CloseHandle(m_Handle);
					m_Handle = IntPtr.Zero;
					m_Pid = 0;
					m_XAddress = 0;
				}
			}

			Process[] processes;
			try
			{
				processes = Process.GetProcessesByName("ClassicUO");
			}
			catch
			{
				return IntPtr.Zero;
			}

			if (processes.Length == 0)
			{
				return IntPtr.Zero;
			}

			m_Handle = OpenProcess(PROCESS_VM_READ | PROCESS_QUERY_INFORMATION, false, processes[0].Id);
			m_Pid = m_Handle == IntPtr.Zero ? 0 : processes[0].Id;
			return m_Handle;
		}

		private static bool ReadAt(IntPtr h, ulong addr, byte[] buf, int count)
		{
			UIntPtr got;
			return ReadProcessMemory(h, (UIntPtr)addr, buf, (UIntPtr)count, out got) && got.ToUInt64() == (ulong)count;
		}

		private static bool IsGraphic(ushort g)
		{
			return (g >= 400 && g <= 411) || (g >= 0x3E9 && g <= 0x3EB);
		}

		/// <summary>
		///     Scans the ClassicUO process for the player position signature and
		///     locks onto the X address. Returns false if no candidate is found.
		/// </summary>
		public static bool Lock()
		{
			var h = Open();
			if (h == IntPtr.Zero)
			{
				return false;
			}

			var buf = new byte[1024 * 1024 + 512];
			UIntPtr addr = UIntPtr.Zero;

			while (true)
			{
				MBI64 mbi;
				if (VirtualQueryEx(h, addr, out mbi, (UIntPtr)Marshal.SizeOf(typeof(MBI64))) == UIntPtr.Zero)
				{
					break;
				}

				var baseAddr = (ulong)mbi.BaseAddress.ToInt64();

				if (mbi.State == 0x1000 && (mbi.Protect & 0x100) == 0 && (mbi.Protect & 0xEE) != 0)
				{
					ulong remain = mbi.RegionSize;
					ulong cur = baseAddr;

					while (remain > 0)
					{
						int want = (int)Math.Min(remain, (ulong)buf.Length - 512);
						UIntPtr got;
						if (!ReadProcessMemory(h, (UIntPtr)cur, buf, (UIntPtr)want, out got) || got.ToUInt64() == 0)
						{
							break;
						}

						int n = (int)got.ToUInt64();

						for (int i = 6; i + 13 <= n; i += 2)
						{
							ushort graphic = BitConverter.ToUInt16(buf, i - 6);
							if (!IsGraphic(graphic))
							{
								continue;
							}

							ushort x = BitConverter.ToUInt16(buf, i);
							ushort y = BitConverter.ToUInt16(buf, i + 2);
							sbyte z = (sbyte)buf[i + 4];

							if (x >= 6144 || y >= 4096)
							{
								continue;
							}

							// Stable trailing pattern after X/Y/Z
							if (buf[i + 5] != 0x00 || buf[i + 6] != 0xFF || buf[i + 7] != 0x00 ||
								buf[i + 8] != 0xFF || buf[i + 9] != 0x01 || buf[i + 10] != 0x00 || buf[i + 11] != 0x01)
							{
								continue;
							}

							m_XAddress = cur + (ulong)i;
							m_LastX = x;
							m_LastY = y;
							m_LastZ = z;
							return true;
						}

						if ((ulong)n < (ulong)want)
						{
							break;
						}

						cur += (ulong)n;
						remain -= (ulong)n;
					}
				}

				if (mbi.RegionSize == 0)
				{
					break;
				}

				addr = (UIntPtr)(baseAddr + mbi.RegionSize);
			}

			return false;
		}

		/// <summary>
		///     Reads the current player position from the locked address.
		///     Returns false if not locked or the read is implausible.
		/// </summary>
		public static bool TryRead(out int x, out int y, out int z)
		{
			x = m_LastX;
			y = m_LastY;
			z = m_LastZ;

			if (m_XAddress == 0)
			{
				return false;
			}

			var h = Open();
			if (h == IntPtr.Zero)
			{
				return false;
			}

			var buf = new byte[5];
			if (!ReadAt(h, m_XAddress, buf, 5))
			{
				return false;
			}

			int nx = BitConverter.ToUInt16(buf, 0);
			int ny = BitConverter.ToUInt16(buf, 2);
			int nz = (sbyte)buf[4];

			if (nx >= 6144 || ny >= 4096)
			{
				return false;
			}

			m_LastX = nx;
			m_LastY = ny;
			m_LastZ = nz;
			x = nx;
			y = ny;
			z = nz;
			return true;
		}
	}
}
