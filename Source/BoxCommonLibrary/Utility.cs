#region Header
// /*
//  *    2018 - BoxCommonLibrary - Utility.cs
//  */
#endregion

#region References
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml.Serialization;
#endregion

namespace TheBox.Common
{
	/// <summary>
	///     Provides general purpose static functions
	/// </summary>
	public class Utility
	{
		#region Imports
		private const int WM_CHAR = 0x0102;
		private const byte VK_SHIFT = 0x10;
		private const byte VK_CONTROL = 0x11;
		private const byte VK_ALT = 0xA4;
		private const byte KEYEVENTF_EXTENDEDKEY = 0x1;
		private const byte KEYEVENTF_KEYUP = 0x2;

		[DllImport("User32")]
		private static extern IntPtr FindWindow(string lpszClassName, string lpszWindowName);

		/// <summary>
		/// Synthesizes keystrokes, mouse motions, and button clicks.
		/// </summary>
		[DllImport("user32.dll")]
		internal static extern uint SendInput(uint nInputs,
		   [MarshalAs(UnmanagedType.LPArray), In] INPUT[] pInputs,
		   int cbSize);

		[StructLayout(LayoutKind.Sequential)]
		public struct INPUT
		{
			public int type;
			public InputUnion U;
		}

		[StructLayout(LayoutKind.Explicit)]
		public struct InputUnion
		{
			[FieldOffset(0)]
			public MOUSEINPUT mi;
			[FieldOffset(0)]
			public KEYBDINPUT ki;
			[FieldOffset(0)]
			public HARDWAREINPUT hi;
		}

		[StructLayout(LayoutKind.Sequential)]
		public struct MOUSEINPUT
		{
			public int dx;
			public int dy;
			public int mouseData;
			public uint dwFlags;
			public uint time;
			public IntPtr dwExtraInfo;
		}

		[StructLayout(LayoutKind.Sequential)]
		public struct KEYBDINPUT
		{
			public ushort wVk;
			public ushort wScan;
			public uint dwFlags;
			public uint time;
			public IntPtr dwExtraInfo;
		}

		[StructLayout(LayoutKind.Sequential)]
		public struct HARDWAREINPUT
		{
			public uint uMsg;
			public ushort wParamL;
			public ushort wParamH;
		}

		[DllImport("user32.dll")]
		private static extern bool SetForegroundWindow(IntPtr hWnd);

		[DllImport("user32.dll")]
		private static extern bool SetFocus(IntPtr hWnd);

		[DllImport("user32.dll")]
		private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

		[DllImport("kernel32.dll")]
		private static extern uint GetCurrentThreadId();

		[DllImport("user32.dll")]
		private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

		[DllImport("User32.dll")]
		private static extern void keybd_event(byte VK, byte Scan, long Flags, long ExtraInfo);
		#endregion

		private static string m_CustomClientPath;
		private static Process m_ClientProcess;

		/// <summary>
		///     Gets or sets the custom client path used when sending commands to the UO window
		/// </summary>
		public static string CustomClientPath
		{
			get => m_CustomClientPath;
			set
			{
				if (value == null || File.Exists(value))
				{
					m_CustomClientPath = value;
				}

				if (value == null && m_ClientProcess != null)
				{
					m_ClientProcess = null;
				}
			}
		}

		/// <summary>
		///     Sends a string message to the UO window
		/// </summary>
		/// <param name="message">A string message that will be sent to UO</param>
		// Issue 38:  	 Message when client not found - Tarion
		// Changed return value to boolean
		// End Issue 38
		public static bool SendToUO(string message)
		{
			var handle = GetClientWindow();

			if (handle.ToInt32() == 0)
			{
				return false;
			}

			// Each character needs a key-down / key-up pair. Sending only
			// key-down events (the previous behaviour) leaves keys logically
			// held down, which ClassicUO's console misinterprets and garbles
			// the text (dropped / reordered characters).
			var input = new INPUT[message.Length * 2 + 2];

			for (int i = 0; i < message.Length; i++)
			{
				input[i * 2] = MakeUnicodeInput(message[i], keyUp: false);
				input[i * 2 + 1] = MakeUnicodeInput(message[i], keyUp: true);
			}

			// Send Enter
			input[message.Length * 2] = MakeVirtualKeyInput(0x0D, keyUp: false);
			input[message.Length * 2 + 1] = MakeVirtualKeyInput(0x0D, keyUp: true);

			if (!FocusClientWindow(handle))
			{
				return false;
			}

			// Give the client a moment to take keyboard focus before the
			// input batch is delivered to the foreground window.
			System.Threading.Thread.Sleep(50);

			return SendInput((uint)input.Length, input, Marshal.SizeOf(typeof(INPUT))) == (uint)input.Length;
		}

		private static INPUT MakeUnicodeInput(char c, bool keyUp)
		{
			return new INPUT
			{
				type = 0x0001, // Keyboard input
				U = new InputUnion
				{
					ki = new KEYBDINPUT
					{
						wVk = 0,
						wScan = c,
						dwFlags = keyUp ? (uint)0x0006 : (uint)0x0004, // KEYEVENTF_UNICODE | KEYEVENTF_KEYUP
						time = 0,
						dwExtraInfo = IntPtr.Zero
					}
				}
			};
		}

		private static INPUT MakeVirtualKeyInput(ushort vk, bool keyUp)
		{
			return new INPUT
			{
				type = 0x0001, // Keyboard input
				U = new InputUnion
				{
					ki = new KEYBDINPUT
					{
						wVk = vk,
						wScan = 0,
						dwFlags = keyUp ? (uint)0x0002 : (uint)0, // KEYEVENTF_KEYUP
						time = 0,
						dwExtraInfo = IntPtr.Zero
					}
				}
			};
		}

		/// <summary>
		///     Brings the client window to the foreground and gives it
		///     keyboard focus. SendInput delivers to the foreground window,
		///     so merely calling SetForegroundWindow is not enough: the
		///     client thread must also be attached so SetFocus actually
		///     moves focus to the client.
		/// </summary>
		private static bool FocusClientWindow(IntPtr handle)
		{
			uint clientThreadId = GetWindowThreadProcessId(handle, out _);
			uint currentThreadId = GetCurrentThreadId();
			bool attached = clientThreadId != 0 && clientThreadId != currentThreadId
				&& AttachThreadInput(currentThreadId, clientThreadId, true);

			bool focused = SetFocus(handle) && SetForegroundWindow(handle);

			if (attached)
			{
				_ = AttachThreadInput(currentThreadId, clientThreadId, false);
			}

			return focused;
		}

		/// <summary>
		///     Finds the process related to the
		/// </summary>
		private static void FindCustomClient()
		{
			if (m_ClientProcess != null)
			{
				return; // Current client process is valid
			}

			if (m_CustomClientPath != null && File.Exists(m_CustomClientPath))
			{
				var processList = Process.GetProcesses();

				foreach (var p in processList)
				{
					try
					{
						if (p.MainModule.FileName.ToLower() == m_CustomClientPath.ToLower())
						{
							m_ClientProcess = p;
							m_ClientProcess.EnableRaisingEvents = true;
							m_ClientProcess.Exited += ClientClosed;
						}
					}
					catch
					{ } // Some processes won't allow access to the MainModule
				}
			}
		}

		/// <summary>
		///     Client closed, reset the process variable
		/// </summary>
		private static void ClientClosed(object sender, EventArgs e)
		{
			m_ClientProcess = null;
		}

		/// <summary>
		///     Sends a macro to the UO window
		/// </summary>
		/// <param name="macroKey">The character representing the macro</param>
		/// <param name="ctrl">Specifies whether ctrl is part of the macro</param>
		/// <param name="shift">Specifies whether ctrl is part of the macro</param>
		/// <param name="alt">Specifies whether ctrl is part of the macro</param>
		public static void SendMacro(Keys macroKey, bool ctrl, bool shift, bool alt)
		{
			var key = (int)macroKey;

			if (key > Byte.MaxValue)
			{
				return;
			}

			var macroChar = (byte)key;

			var hwnd = GetClientWindow();

			if (hwnd != IntPtr.Zero)
			{
				_ = SetForegroundWindow(hwnd);
				_ = SetFocus(hwnd);

				if (ctrl)
				{
					keybd_event(VK_CONTROL, 0, KEYEVENTF_EXTENDEDKEY, 0);
				}

				if (shift)
				{
					keybd_event(VK_SHIFT, 0, KEYEVENTF_EXTENDEDKEY, 0);
				}

				if (alt)
				{
					keybd_event(VK_ALT, 0, KEYEVENTF_EXTENDEDKEY, 0);
				}

				keybd_event(macroChar, 0, 0, 0);
				keybd_event(macroChar, 0, KEYEVENTF_KEYUP, 0);

				if (ctrl)
				{
					keybd_event(VK_CONTROL, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, 0);
				}

				if (shift)
				{
					keybd_event(VK_SHIFT, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, 0);
				}

				if (alt)
				{
					keybd_event(VK_ALT, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, 0);
				}
			}
		}

		/// <summary>
		///     Finds a pointer to the client window handle
		/// </summary>
		/// <returns>An IntPtr window handle</returns>
		public static IntPtr GetClientWindow()
		{
			var handle = FindWindow("Ultima Online", null);

			if (handle.ToInt32() == 0)
			{
				handle = FindWindow("Ultima Online Third Dawn", null);
			}

			if (handle.ToInt32() == 0)
			{
				FindCustomClient();

				if (m_ClientProcess != null)
				{
					handle = m_ClientProcess.MainWindowHandle;
				}
			}

			return handle;
		}

		/// <summary>
		///     Brings the client window to front
		/// </summary>
		public static void BringClientToFront()
		{
			var handle = GetClientWindow();

			if (handle.ToInt32() == 0)
			{
				return;
			}

			_ = SetForegroundWindow(handle);
		}

		/// <summary>
		///     Brings the specified window to the front of the Z order
		/// </summary>
		/// <param name="handle">A pointer to the window handle</param>
		public static void BringWindowToFront(IntPtr handle)
		{
			_ = SetForegroundWindow(handle);
		}

		/// <summary>
		///     Verifies if a directory exists and if it doesn't it creates it
		/// </summary>
		/// <param name="path">The folder to ensure</param>
		public static void EnsureDirectory(string path)
		{
			if (!Directory.Exists(path))
			{
				_ = Directory.CreateDirectory(path);
			}
		}

		/// <summary>
		///     Validates a number ensuring it's withing the supplied bounds
		/// </summary>
		/// <param name="value">The numder to validate</param>
		/// <param name="min">The lower bound for the value</param>
		/// <param name="max">The upper bound for the value</param>
		/// <returns>The validated number</returns>
		public static int ValidateNumber(int value, int min, int max)
		{
			if (value < min)
			{
				return min;
			}

			if (value > max)
			{
				return max;
			}

			return value;
		}

		/// <summary>
		///     Saves a serializable XML object to a XML file
		/// </summary>
		/// <param name="obj">The object to save</param>
		/// <param name="filename">The filename where the object should be saved</param>
		/// <returns>True if succesful, false otherwise</returns>
		public static bool SaveXml(object obj, string filename)
		{
			FileStream stream = null;

			try
			{
				stream = new FileStream(filename, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
				var serializer = new XmlSerializer(obj.GetType());
				serializer.Serialize(stream, obj);
				stream.Close();

				return true;
			}
			catch
			{
				if (stream != null)
				{
					stream.Close();
				}

				return false;
			}
		}

		/// <summary>
		///     Loads an object from a XML file
		/// </summary>
		/// <param name="type">The type of the object stored in the XML file</param>
		/// <param name="filename">The filename to load</param>
		/// <returns>The object read, null if failed</returns>
		public static object LoadXml(Type type, string filename)
		{
			FileStream stream = null;

			try
			{
				stream = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read);
				var serializer = new XmlSerializer(type);
				var obj = serializer.Deserialize(stream);
				stream.Close();

				return obj;
			}
			catch
			{
				if (stream != null)
				{
					stream.Close();
				}

				return null;
			}
		}

		/// <summary>
		///     Draws a border around a control
		/// </summary>
		/// <param name="c">The control that should be applied the border</param>
		/// <param name="g">The graphics on which to draw</param>
		public static void DrawBorder(Control c, Graphics g)
		{
			var pen = new Pen(SystemColors.ControlDark);
			g.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1);
			pen.Dispose();
		}

		/// <summary>
		///     Extracts an embedded resource and saves it to file
		/// </summary>
		/// <param name="assembly">The assmebly containing the resource</param>
		/// <param name="resource">The resource name</param>
		/// <param name="filename">The target filename for the resource</param>
		public static void ExtractEmbeddedResource(Assembly assembly, string resource, string filename)
		{
			var stream = assembly.GetManifestResourceStream(resource);
			var fStream = new FileStream(filename, FileMode.Create, FileAccess.Write, FileShare.Read);

			var data = new byte[stream.Length];
			_ = stream.Read(data, 0, (int)stream.Length);

			fStream.Write(data, 0, data.Length);

			stream.Close();
			fStream.Flush();
			fStream.Close();
		}

		/// <summary>
		///     Retrieves an embedded xml-serialized object from a stream
		/// </summary>
		/// <param name="type">The type of the object</param>
		/// <param name="resource">The name of the resource</param>
		/// <param name="asm">The assembly containing the resource</param>
		/// <returns>The embedded object</returns>
		public static object GetEmbeddedObject(Type type, string resource, Assembly asm)
		{
			if (resource == null || resource.Length == 0)
			{
				return null;
			}

			var stream = asm.GetManifestResourceStream(resource);

			if (stream == null)
			{
				return null;
			}

			var serializer = new XmlSerializer(type);
			object obj = null;

			try
			{
				obj = serializer.Deserialize(stream);
			}
			catch
			{ }

			stream.Close();
			return obj;
		}

		/// <summary>
		///     Retrieves the name of a directory
		/// </summary>
		/// <param name="path">The directory</param>
		/// <returns>A string containing the name of a directory</returns>
		public static string GetDirectoryName(string path)
		{
			var parts = path.Split(Path.DirectorySeparatorChar);

			if (parts.Length == 0)
			{
				return null;
			}

			return parts[parts.Length - 1];
		}

		/// <summary>
		///     Copies a directory and all of its contents
		/// </summary>
		/// <param name="source">The source directory</param>
		/// <param name="dest">The destination directory</param>
		/// <remarks>
		///     This function exists because the Directory.Move() function doesn't
		///     allow directories to be moved between volumes
		/// </remarks>
		/// <returns>True if the operation has been successful</returns>
		public static bool CopyDirectory(string source, string dest)
		{
			var files = Directory.GetFiles(source);
			var folders = Directory.GetDirectories(source);

			EnsureDirectory(dest);

			foreach (var file in files)
			{
				var newFile = Path.Combine(dest, Path.GetFileName(file));

				try
				{
					File.Copy(file, newFile);
				}
				catch
				{
					return false;
				}
			}

			foreach (var folder in folders)
			{
				var name = GetDirectoryName(folder);

				if (name != null)
				{
					var destDir = Path.Combine(dest, name);

					if (!CopyDirectory(folder, destDir))
					{
						return false;
					}
				}
				else
				{
					return false;
				}
			}

			return true;
		}
	}
}
