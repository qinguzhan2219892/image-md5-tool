using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace ImageCopy {
    internal static class Shell {
        [ComImport,Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        class OpenDialog {}
        [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem {
            void BindToHandler(IntPtr c,ref Guid handler,ref Guid iid,out IntPtr value);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)]out string name);
            void GetAttributes(uint mask,out uint value);
            void Compare(IShellItem other,uint hint,out int result);
        }
        [ComImport,Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileDialog {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count,IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events,out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)]string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)]out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)]string label);
            void GetResult(out IShellItem item);
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=true)]
        static extern int SHCreateItemFromParsingName(string pszPath,IntPtr context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)]out IShellItem item);

        internal static string Folder(Window owner,string title,string initial) {
            IFileDialog dialog=null;IShellItem result=null, start=null;
            try {
                dialog=(IFileDialog)new OpenDialog();
                uint flags;
                dialog.GetOptions(out flags);
                // FOS_PICKFOLDERS | FORCEFILESYSTEM | PATHMUSTEXIST | NOCHANGEDIR | DONTADDTORECENT
                dialog.SetOptions(flags|0x20|0x40|0x800|8|0x2000000);
                dialog.SetTitle(title);
                dialog.SetOkButtonLabel("选择文件夹");
                if(!String.IsNullOrEmpty(initial) && Directory.Exists(initial)) {
                    Guid id=typeof(IShellItem).GUID;
                    if(SHCreateItemFromParsingName(initial,IntPtr.Zero,ref id,out start)>=0)dialog.SetFolder(start);
                }
                int hr=dialog.Show(new WindowInteropHelper(owner).Handle);
                if(hr==unchecked((int)0x800704c7))return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out result);string path;
                result.GetDisplayName(0x80058000,out path);
                return path;
            } finally {
                if(start!=null)Marshal.ReleaseComObject(start);
                if(result!=null)Marshal.ReleaseComObject(result);
                if(dialog!=null)Marshal.ReleaseComObject(dialog);
            }
        }
        internal static string[] Pictures(Window owner,string initial) {
            var picker=new OpenFileDialog{
                Title="添加图片（可多选）",CheckFileExists=true,Multiselect=true,RestoreDirectory=true,
                Filter="支持的图片|"+ImageFormats.Filter+"|所有文件|*.*"
            };
            if(!String.IsNullOrEmpty(initial)&&Directory.Exists(initial))picker.InitialDirectory=initial;
            return picker.ShowDialog(owner)==true?picker.FileNames:null;
        }
        internal static string SaveReport(Window owner,string initial) {
            var picker=new SaveFileDialog{
                Title="导出 MD5 对照表",FileName="图片MD5记录_"+DateTime.Now.ToString("yyyyMMdd_HHmmss")+".csv",
                Filter="CSV 表格|*.csv",AddExtension=true,DefaultExt=".csv",RestoreDirectory=true,OverwritePrompt=true
            };
            if(!String.IsNullOrEmpty(initial)&&Directory.Exists(initial))picker.InitialDirectory=initial;
            return picker.ShowDialog(owner)==true?picker.FileName:null;
        }
        internal static void View(string path,bool select) {
            if(select && !File.Exists(Files.ForIO(path)))throw new FileNotFoundException();
            if(!select && !Directory.Exists(Files.ForIO(path)))throw new DirectoryNotFoundException();
            string explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
            string quoted="\""+path.Replace("\"","")+"\"";
            Process.Start(new ProcessStartInfo(explorer,(select?"/select,":"")+quoted){UseShellExecute=false});
        }
    }
}
