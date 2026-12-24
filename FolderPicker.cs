using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
namespace XradiaTiff {
    [ComImport,Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ShellItem {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint type,[MarshalAs(UnmanagedType.LPWStr)]out string path);
    }
    [ComImport,Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface FolderDialog {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise();
        void SetOptions(uint v); void GetOptions(out uint v); void SetDefaultFolder(); void SetFolder(ShellItem item);
        void GetFolder();void GetCurrentSelection(); void SetFileName(); void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)]string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)]string title);
        void SetFileNameLabel();void GetResult(out ShellItem item);
    }
    static class Picker {
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid guid,out ShellItem result);
        public static string Folder(Window owner,string original,bool input=false) {
            var dialog=(FolderDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")));
            try {
                uint flags;
                dialog.GetOptions(out flags);
                dialog.SetOptions(flags|0x20u|0x40u|0x800u);
                dialog.SetTitle(input?"选择包含 TXM 文件的输入文件夹":"选择输出文件夹");dialog.SetOkButtonLabel("选择此文件夹");
                if(Directory.Exists(original)) {
                    Guid id=typeof(ShellItem).GUID;
                    ShellItem old;
                    if(SHCreateItemFromParsingName(original,IntPtr.Zero,ref id,out old)>=0) {
                        try{dialog.SetFolder(old);}finally{Marshal.ReleaseComObject(old);}
                    }
                }
                int hr=dialog.Show(new WindowInteropHelper(owner).Handle);
                if(hr==unchecked((int)0x800704C7))return null;
                Marshal.ThrowExceptionForHR(hr);
                ShellItem result;dialog.GetResult(out result);
                try {string path;result.GetDisplayName(0x80058000u,out path);return path;}
                finally{Marshal.ReleaseComObject(result);}
            } finally {Marshal.ReleaseComObject(dialog);}
        }
    }
}
