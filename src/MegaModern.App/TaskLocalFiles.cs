using System.IO;
using System.Runtime.InteropServices;

namespace MegaModern.App;

internal static class TaskLocalFiles
{
    public static IReadOnlyList<string> Find(TransferItem item)
    {
        if (!Path.IsPathFullyQualified(item.Destination)) throw new IOException("任务的保存位置不是完整路径。");
        var destination = Path.GetFullPath(item.Destination); var directory = Path.GetDirectoryName(destination)!;
        var paths = new List<string>();
        if (item.State == TransferState.Completed && File.Exists(destination)) paths.Add(destination);
        var part = Path.Combine(directory, $".megamodern-{item.Id:N}.part");
        foreach (var candidate in new[] { part, part + ".json" }) if (File.Exists(candidate)) paths.Add(candidate);
        if (Directory.Exists(directory))
            foreach (var candidate in Directory.EnumerateFiles(directory, Path.GetFileName(part) + ".repair-*.bak"))
                if (int.TryParse(Path.GetFileName(candidate)[(Path.GetFileName(part).Length + 8)..^4], out var index) && index >= 0) paths.Add(candidate);
        return paths;
    }
}

internal static class WindowsRecycleBin
{
    // IFileOperation runs on its own STA. Only exact file paths are accepted; connected HTML folders and subdirectories are excluded.
    public static Task DeleteAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return Task.CompletedTask;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            IFileOperation? operation = null; var items = new List<IntPtr>();
            try
            {
                operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new("3AD05575-8857-4850-9277-11B85BDB8E09"), throwOnError: true)!)!;
                operation.SetOperationFlags(0x0004 | 0x0010 | 0x0400 | 0x1000 | 0x2000 | 0x00080000 | 0x00100000 | 0x20000000);
                foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Path.IsPathFullyQualified(path) || (File.GetAttributes(path) & FileAttributes.Directory) != 0) throw new IOException("只允许删除任务对应的单个文件。");
                    var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                    Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item)); items.Add(item);
                    operation.DeleteItem(item, IntPtr.Zero);
                }
                operation.PerformOperations(); operation.GetAnyOperationsAborted(out var aborted);
                if (aborted || paths.Any(File.Exists)) throw new IOException("部分文件未能移入回收站，可能被占用、权限不足或所在位置不支持回收站。");
                completion.SetResult();
            }
            catch (Exception e) { completion.SetException(e); }
            finally { foreach (var item in items) Marshal.Release(item); if (operation is not null) Marshal.FinalReleaseComObject(operation); }
        }) { IsBackground = true, Name = "MegaModern.RecycleFiles" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IntPtr shellItem);

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie); void Unadvise(uint cookie);
        void SetOperationFlags(uint flags); void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(IntPtr dialog); void SetProperties(IntPtr properties); void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IntPtr item); void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr destination);
        void CopyItem(IntPtr item, IntPtr destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr destination);
        void DeleteItem(IntPtr item, IntPtr sink); void DeleteItems(IntPtr items);
        void NewItem(IntPtr destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
        void PerformOperations(); void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
