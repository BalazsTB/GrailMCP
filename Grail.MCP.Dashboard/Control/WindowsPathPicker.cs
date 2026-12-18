using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Grail.MCP.Dashboard.Control;

/// <summary>
/// Hosts the Windows Shell's file and folder dialogs without requiring a desktop runtime for the console app.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsPathPicker
{
    /// <summary>
    /// Keeps the dialog and its Shell objects on one STA thread, independent of the console's async input loop.
    /// </summary>
    public static Task<string?> BrowseAsync(bool folder, string? directory)
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(Show(folder, directory)); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true, Name = "Grail settings picker" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    /// <summary>
    /// Returns an existing file system path or null when the user dismisses the dialog.
    /// </summary>
    private static string? Show(bool folder, string? directory)
    {
        const int cancelled = unchecked((int)0x800704C7);
        const uint noChangeDir = 0x8, pickFolders = 0x20, forceFileSystem = 0x40, fileMustExist = 0x1000;
        const uint fileSystemPath = 0x80058000;
        var type = Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"), true)!;
        var dialog = (IFileDialog)Activator.CreateInstance(type)!;
        IShellItem? start = null, selected = null;
        try
        {
            dialog.SetOptions(dialog.GetOptions() | noChangeDir | forceFileSystem | (folder ? pickFolders : fileMustExist));
            dialog.SetTitle(folder ? "Add a notes folder" : "Choose a project or solution");
            if (!folder)
            {
                var filter = new Filter { Name = "Projects and solutions", Pattern = "*.csproj;*.sln;*.slnx" };
                dialog.SetFileTypes(1, ref filter);
            }
            if (Directory.Exists(directory))
            {
                var id = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(directory, 0, ref id, out start) >= 0)
                    dialog.SetFolder(start);
            }

            var status = dialog.Show(0);
            if (status == cancelled) return null;
            Marshal.ThrowExceptionForHR(status);
            selected = dialog.GetResult();
            return selected.GetDisplayName(fileSystemPath);
        }
        finally
        {
            if (selected is not null) Marshal.ReleaseComObject(selected);
            if (start is not null) Marshal.ReleaseComObject(start);
            Marshal.ReleaseComObject(dialog);
        }
    }

    /// <summary>
    /// Resolves the initial directory to an item understood by the Shell.
    /// </summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid id, out IShellItem item);

    /// <summary>
    /// A COMDLG_FILTERSPEC with the display name and allowed file extensions.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Filter
    {
        public string Name;
        public string Pattern;
    }

    /// <summary>
    /// Native IFileDialog methods in Windows SDK vtable order through GetResult.
    /// </summary>
    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        // Display the modal dialog and preserve the cancellation HRESULT.
        [PreserveSig] int Show(nint owner);
        // Restrict the file list to supported project and solution files.
        void SetFileTypes(uint count, ref Filter filter);
        // Select the active filter.
        void SetFileTypeIndex(uint index);
        // Read the active filter.
        uint GetFileTypeIndex();
        // Register a dialog event handler.
        uint Advise(nint events);
        // Unregister a dialog event handler.
        void Unadvise(uint cookie);
        // Apply the requested file system and folder modes.
        void SetOptions(uint options);
        // Read the defaults before adding picker flags.
        uint GetOptions();
        // Supply a fallback directory.
        void SetDefaultFolder(IShellItem folder);
        // Navigate to the current draft directory.
        void SetFolder(IShellItem folder);
        // Read the currently displayed directory.
        IShellItem GetFolder();
        // Read the highlighted item.
        IShellItem GetCurrentSelection();
        // Set the editable file name.
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        // Read the editable file name.
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetFileName();
        // Label the picker for its settings field.
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        // Change the confirmation button.
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        // Change the file name label.
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        // Retrieve the confirmed item.
        IShellItem GetResult();
    }

    /// <summary>
    /// Native IShellItem methods in Windows SDK vtable order through GetDisplayName.
    /// </summary>
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        // Bind the Shell item to an object handler.
        nint BindToHandler(nint context, ref Guid handler, ref Guid id);
        // Retrieve the parent Shell item.
        IShellItem GetParent();
        // Return the selected item as a file system path.
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint format);
    }
}
