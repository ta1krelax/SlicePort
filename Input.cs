using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using STATSTG=System.Runtime.InteropServices.ComTypes.STATSTG;
namespace XradiaTiff {
    // Use a read-only ILockBytes on a synchronous file. This avoids letting OLE
    // memory-map entire smaller files into the application's working set.
    [ComVisible(true),Guid("0000000A-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IBytes {
        [PreserveSig] int ReadAt(long offset,IntPtr buffer,int size,IntPtr read);
        [PreserveSig] int WriteAt(long offset,IntPtr buffer,int size,IntPtr written);
        [PreserveSig] int Flush();
        [PreserveSig] int SetSize(long size);
        [PreserveSig] int LockRegion(long offset,long size,int type);
        [PreserveSig] int UnlockRegion(long offset,long size,int type);
        [PreserveSig] int Stat(out STATSTG stat,int flags);
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class ReadFileBytes : IBytes,IDisposable {
        const int Denied=unchecked((int)0x80030005),Fault=unchecked((int)0x8003001E);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool SetFilePointerEx(SafeFileHandle file,long pos,IntPtr result,uint method);
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool ReadFile(SafeFileHandle file,IntPtr buffer,int size,out int done,IntPtr ov);
        readonly FileStream stream;
        readonly SafeFileHandle handle;
        readonly long length;
        readonly object sync=new object();
        public ReadFileBytes(string path) {
            stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,4096,FileOptions.None);
            try { length=stream.Length;handle=stream.SafeFileHandle; }
            catch {stream.Dispose();throw;}
        }
        public int ReadAt(long offset,IntPtr buffer,int size,IntPtr read) {
            lock(sync) {
                int count=0;
                if(read!=IntPtr.Zero)Marshal.WriteInt32(read,0);
                if(offset<0||size<0||!SetFilePointerEx(handle,offset,IntPtr.Zero,0)||
                    !ReadFile(handle,buffer,size,out count,IntPtr.Zero))return Fault;
                if(read!=IntPtr.Zero)Marshal.WriteInt32(read,count);
                return count==size?0:1;
            }
        }
        public int WriteAt(long offset,IntPtr buffer,int size,IntPtr written){return Denied;}
        public int Flush(){return 0;}
        public int SetSize(long size){return Denied;}
        public int LockRegion(long offset,long size,int type){return Denied;}
        public int UnlockRegion(long offset,long size,int type){return Denied;}
        public int Stat(out STATSTG stat,int flags) {stat=new STATSTG{type=3,cbSize=length};return 0;}
        public void Dispose(){stream.Dispose();}
    }
}
