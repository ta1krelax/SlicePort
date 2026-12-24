using System;
using System.Runtime.InteropServices;
using System.IO;
using System.Globalization;
using System.Threading;
using IStream=System.Runtime.InteropServices.ComTypes.IStream;

namespace XradiaTiff {
    // Only the read-only methods in the initial portion of IStorage are used.
    [ComImport, Guid("0000000B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Storage {
        void CreateStream();
        void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr reserved, int flags, int unused, out IStream stream);
        void CreateStorage();
        void OpenStorage([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr priority, int flags, IntPtr exclude, int unused, out Storage child);
    }

    sealed class Doc : IDisposable {
        [DllImport("ole32.dll",CharSet=CharSet.Unicode, PreserveSig=false)]
        static extern void StgOpenStorageOnILockBytes([MarshalAs(UnmanagedType.Interface)] IBytes bytes, IntPtr pri, int flags, IntPtr exclude, int res, out Storage doc);
        Storage root; ReadFileBytes source;
        public Doc(string path) {
            source=new ReadFileBytes(path);
            try { StgOpenStorageOnILockBytes(source,IntPtr.Zero,16,IntPtr.Zero,0,out root); }
            catch (COMException e) {
                source.Dispose();
                throw new IOException("无法只读打开文件。请检查路径、文件格式，并确认重构已完成且文件未被独占。 (0x"+e.ErrorCode.ToString("X8")+")",e);
            }
        }
        Doc(Storage s) { root = s; }
        public Doc Open(string name) {
            Storage s;
            try { root.OpenStorage(name, IntPtr.Zero,16,IntPtr.Zero,0,out s); }
            catch(COMException e) { throw new InvalidDataException("无法读取数据组 "+name+"，请检查文件是否完整。",e); }
            return new Doc(s);
        }
        public IStream Stream(string name, int expected) {
            IStream s;
            root.OpenStream(name,IntPtr.Zero,16,0,out s);
            try {
                System.Runtime.InteropServices.ComTypes.STATSTG st;
                s.Stat(out st,1);
                if (st.cbSize!=expected)
                    throw new InvalidDataException(name+" 长度异常，应为 "+expected+" 字节，实际为 "+st.cbSize+" 字节。");
                return s;
            } catch { Marshal.ReleaseComObject(s); throw; }
        }
        public unsafe static void Read(IStream s, byte[] bytes,int count) {
            int n=0;
            s.Read(bytes,count,(IntPtr)(&n));
            if (n!=count) throw new EndOfStreamException("读取不完整，转换已停止。");
        }
        public byte[] Word(string name) {
            var b=new byte[4];
            var s=Stream(name,4);
            try { Read(s,b,4); } finally { Marshal.ReleaseComObject(s); }
            return b;
        }
        public int Int(string name) {
            try { return BitConverter.ToInt32(Word(name),0); }
            catch(COMException e) { throw new InvalidDataException("缺少 Xradia 图像信息 "+name+"。",e); }
        }
        public float? Optional(string name) {
            try {
                float f=BitConverter.ToSingle(Word(name),0);
                if(!float.IsNaN(f) && !float.IsInfinity(f)) return f;
            } catch(COMException) {} catch(InvalidDataException) {}
            return null;
        }
        public void Dispose() { if(root!=null) Marshal.ReleaseComObject(root); root=null; if(source!=null)source.Dispose(); }
    }

    sealed class Volume {
        public int Width,Height,Count,Code,Bytes;
        public float? Pixel,Scale,Offset;
        public string PathName,Ext;
        public long Length,Stamp;
        public string Kind { get { return Ext==".txm"?"重构切片":Ext==".txrm"?"原始投影":"单幅图像"; } }
        public string Dtype { get { return Code==5?"UInt16":"Float32"; } }
        public string PixelText { get { return Pixel.HasValue?Pixel.Value.ToString("G7",CultureInfo.InvariantCulture)+" µm":"未标定"; } }
        public string Unit { get { return Ext==".txrm"?"帧":"层"; } }
        public static Volume Read(Doc root,string path) {
            var f=new FileInfo(path);
            var a=new Volume {PathName=f.FullName,Length=f.Length,Stamp=f.LastWriteTimeUtc.Ticks,Ext=f.Extension.ToLowerInvariant()};
            if(a.Ext!=".txm"&&a.Ext!=".txrm"&&a.Ext!=".xrm")
                throw new InvalidDataException("请选择 Xradia 的 .txm、.txrm 或 .xrm 文件。");
            using(var m=root.Open("ImageInfo")) {
                a.Width=m.Int("ImageWidth"); a.Height=m.Int("ImageHeight");
                a.Count=m.Int("NoOfImages"); a.Code=m.Int("DataType");
                if(a.Code!=5&&a.Code!=10) throw new InvalidDataException("不支持 DataType = "+a.Code+"，仅支持 UInt16 (5) 和 Float32 (10)。");
                a.Pixel=m.Optional("PixelSize");
                if(!(a.Pixel>0)) a.Pixel=null;
                a.Scale=m.Optional("AbsorptionScaleFactor"); a.Offset=m.Optional("AbsorptionScaleOffset");
                if(a.Count<=0||a.Count>1000000||a.Width<=0||a.Height<=0||
                   (long)a.Width*a.Height>int.MaxValue/(a.Code==5?2:4))
                    throw new InvalidDataException("图像尺寸或数量异常，单层需小于 2 GiB。");
                a.Bytes=a.Width*a.Height*(a.Code==5?2:4);
                if((long)a.Bytes*a.Count>a.Length) throw new InvalidDataException("数据长度不足。请确认文件未损坏且重构已完整写入。");
            }
            return a;
        }
        public void Recheck(Doc root) {
            var a=Read(root,PathName);
            if(a.Stamp!=Stamp||a.Length!=Length||a.Width!=Width||a.Height!=Height||a.Count!=Count||a.Code!=Code)
                throw new IOException("源文件已更新，请重新选择文件。");
        }
        public static string Group(int i) { return "ImageData"+((i-1)/100+1); }
        public IStream Image(Doc g,int i) {
            try { return g.Stream("Image"+i,Bytes); }
            catch(COMException e) { throw new InvalidDataException("无法读取第 "+i+" "+Unit+"，请检查数据是否完整。",e); }
        }
    }

    // Downsample directly while reading. The display window is never applied to the TIFF.
    sealed class Thumb {
        public int W,H,Index;
        public byte[] Gray;
        public static Thumb Load(Doc root,Volume v,int index,CancellationToken token) {
            if(Hardware.Get().Usable<160*Hardware.MB) return null;
            double ratio=Math.Min(1.0,480.0/Math.Max(v.Width,v.Height));
            var t=new Thumb{W=Math.Max(1,(int)(ratio*v.Width)),H=Math.Max(1,(int)(ratio*v.Height)),Index=index};
            var values=new float[t.W*t.H];
            int bpp=v.Code==5?2:4;
            byte[] buf=new byte[Math.Min(v.Bytes,2*1024*1024)];
            using(var group=root.Open(Volume.Group(index))) {
                var s=v.Image(group,index);
                try {
                    int k=0;
                    for(int pos=0;pos<v.Bytes;pos+=Math.Min(v.Bytes-pos,buf.Length)){
                        token.ThrowIfCancellationRequested();
                        int size=Math.Min(v.Bytes-pos,buf.Length);
                        Doc.Read(s,buf,size);
                        while(k<values.Length) {
                            int row=(int)((k/t.W+0.5)*v.Height/t.H);
                            int col=(int)((k%t.W+0.5)*v.Width/t.W);
                            int at=(row*v.Width+col)*bpp-pos;
                            if(at>=size) break;
                            float f=bpp==2?(float)BitConverter.ToUInt16(buf,at):BitConverter.ToSingle(buf,at);
                            values[k++]=(float.IsNaN(f)||float.IsInfinity(f))?0:f;
                        }
                    }
                } finally {Marshal.ReleaseComObject(s);}
            }
            token.ThrowIfCancellationRequested();
            var sorted=(float[])values.Clone();
            Array.Sort(sorted);
            int first=0,last=sorted.Length-1;
            if(sorted[0]==0) { while(first<last&&sorted[first]==0) first++; }
            double low=sorted[first+(last-first)/100], high=sorted[last-(last-first)/100];
            if(high<=low){low=sorted[0];high=sorted[last];}
            t.Gray=new byte[values.Length];
            for(int i=0;i<values.Length;i++) t.Gray[i]=(byte)Math.Max(0,Math.Min(255,255*(values[i]-low)/Math.Max(1e-40,high-low)));
            return t;
        }
    }
}
