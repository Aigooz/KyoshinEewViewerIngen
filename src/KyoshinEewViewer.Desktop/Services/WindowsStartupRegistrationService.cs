using KyoshinEewViewer.Core;
using Microsoft.Win32;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KyoshinEewViewer.Desktop.Services;

[SupportedOSPlatform("windows")]
public sealed class WindowsStartupRegistrationService : IStartupRegistrationService
{
	private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
	private const string StartupApprovedFolderPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
	private const string StartupApprovedRunPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
	private const string ValueName = "KyoshinEewViewer";
	private const string ShortcutName = "KyoshinEewViewer.lnk";
	private const string LegacyShortcutName = "KyoshinEewViewer.exe - 快捷方式.lnk";

	public bool IsEnabled
	{
		get
		{
			var startupDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
			var shortcutPath = Path.Combine(startupDirectory, ShortcutName);
			var shortcutEnabled = File.Exists(shortcutPath) && !IsDisabled(StartupApprovedFolderPath, ShortcutName);

			using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath);
			var runEntryEnabled = runKey?.GetValue(ValueName) is string value
				&& !string.IsNullOrWhiteSpace(value)
				&& !IsDisabled(StartupApprovedRunPath, ValueName);
			return shortcutEnabled || runEntryEnabled;
		}
	}

	public void SetEnabled(bool enabled)
	{
		var startupDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
		if (string.IsNullOrWhiteSpace(startupDirectory))
			throw new InvalidOperationException("Unable to determine the current user's Startup folder.");

		Directory.CreateDirectory(startupDirectory);
		var shortcutPath = Path.Combine(startupDirectory, ShortcutName);

		if (enabled)
		{
			CreateStartupShortcut(shortcutPath);
			ClearStartupApproved(StartupApprovedFolderPath, ShortcutName);
			RemoveLegacyStartupEntries(startupDirectory, shortcutPath);
			RemoveRunRegistration();
			return;
		}

		RemoveLegacyStartupEntries(startupDirectory, shortcutPath);
		if (File.Exists(shortcutPath))
			File.Delete(shortcutPath);
		ClearStartupApproved(StartupApprovedFolderPath, ShortcutName);
		RemoveRunRegistration();
	}

	private static void CreateStartupShortcut(string shortcutPath)
	{
		var executablePath = Environment.ProcessPath;
		if (string.IsNullOrWhiteSpace(executablePath))
			throw new InvalidOperationException("Unable to determine the application executable path.");

		var workingDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
		var arguments = $"-c {QuoteArgument(workingDirectory)}";
		if (string.Equals(Path.GetFileNameWithoutExtension(executablePath), "dotnet", StringComparison.OrdinalIgnoreCase))
		{
			var assemblyName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name;
			if (string.IsNullOrWhiteSpace(assemblyName))
				throw new InvalidOperationException("Unable to determine the application assembly path.");

			var assemblyPath = Path.Combine(AppContext.BaseDirectory, $"{assemblyName}.dll");
			if (!File.Exists(assemblyPath))
				throw new FileNotFoundException("Unable to locate the application assembly.", assemblyPath);
			arguments = $"{QuoteArgument(assemblyPath)} {arguments}";
		}

		object? shellLink = null;
		try
		{
			shellLink = new ShellLinkClass();
			var link = (IShellLinkW)shellLink;
			link.SetPath(executablePath);
			link.SetArguments(arguments);
			link.SetWorkingDirectory(workingDirectory);
			link.SetShowCmd(1);
			((IPersistFile)shellLink).Save(shortcutPath, true);
		}
		finally
		{
			if (shellLink is not null && Marshal.IsComObject(shellLink))
				Marshal.FinalReleaseComObject(shellLink);
		}
	}

	private static void RemoveLegacyStartupEntries(string startupDirectory, string currentShortcutPath)
	{
		foreach (var name in new[] { ShortcutName, LegacyShortcutName })
		{
			var path = Path.Combine(startupDirectory, name);
			if (string.Equals(path, currentShortcutPath, StringComparison.OrdinalIgnoreCase))
				continue;
			if (!File.Exists(path))
				continue;

			File.Delete(path);
			ClearStartupApproved(StartupApprovedFolderPath, name);
		}

		ClearStartupApproved(StartupApprovedRunPath, ValueName);
	}

	private static void RemoveRunRegistration()
	{
		using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
		runKey?.DeleteValue(ValueName, throwOnMissingValue: false);
	}

	private static bool IsDisabled(string keyPath, string valueName)
	{
		using var key = Registry.CurrentUser.OpenSubKey(keyPath);
		return key?.GetValue(valueName) is byte[] state && state.Length > 0 && state[0] == 0x03;
	}

	private static void ClearStartupApproved(string keyPath, string valueName)
	{
		using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
		key?.DeleteValue(valueName, throwOnMissingValue: false);
	}

	private static string QuoteArgument(string value) => $"\"{value}\"";

	[ComImport]
	[Guid("00021401-0000-0000-C000-000000000046")]
	private class ShellLinkClass { }

	[ComImport]
	[Guid("000214F9-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IShellLinkW
	{
		void GetPath(IntPtr file, int fileLength, IntPtr findData, uint flags);
		void GetIDList(out IntPtr idList);
		void SetIDList(IntPtr idList);
		void GetDescription(IntPtr name, int nameLength);
		void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
		void GetWorkingDirectory(IntPtr directory, int directoryLength);
		void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
		void GetArguments(IntPtr arguments, int argumentsLength);
		void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
		void GetHotkey(out short hotkey);
		void SetHotkey(short hotkey);
		void GetShowCmd(out int showCommand);
		void SetShowCmd(int showCommand);
		void GetIconLocation(IntPtr iconPath, int iconPathLength, out int iconIndex);
		void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);
		void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
		void Resolve(IntPtr window, uint flags);
		void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
	}

	[ComImport]
	[Guid("0000010b-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IPersistFile
	{
		void GetClassID(out Guid classId);
		[PreserveSig]
		int IsDirty();
		void Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, uint mode);
		void Save([MarshalAs(UnmanagedType.LPWStr)] string fileName, bool remember);
		void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string fileName);
		void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string fileName);
	}
}
