using System;
using System.IO;
using System.Text;
using System.Globalization;

namespace XradiaTiff {
    // One uncompressed, little-endian, grayscale strip per page. Each IFD and
    // its variable-length fields fit into the 512-byte prefix of that page.
    sealed class Tiff {
        public const int Prefix=512;
        readonly Volume v;
        public readonly long Stride,Size;
        public readonly bool Big,Stack;
        public readonly int First,Last;
        public int Count {get{return Last-First+1;}}
        public string Format {get{return Stack?(Big?"BigTIFF":"多页 TIFF"):"TIFF 序列";}}
        public Tiff(Volume source,int first,int last,bool stack) {
            v=source; First=first; Last=last; Stack=stack;
            if(first<1||last>v.Count||first>last) throw new ArgumentException("请检查导出范围。");
            Stride=Prefix+((v.Bytes+7L)&~7L); Size=Stride*Count;
            Big=stack&&Size>=0xFFFFFFFFL;
        }
        void Entry(BinaryWriter w,int tag,int type,int count,long value) {
            w.Write((ushort)tag); w.Write((ushort)type);
            if(Big){w.Write((long)count);w.Write(value);}
            else{w.Write((uint)count);w.Write(checked((uint)value));}
        }
        public void StartPage(FileStream dest,int index) {
            long start=Stack?(index-First)*Stride:0;
            if(dest.Position!=start) throw new InvalidDataException("写入位置异常。");
            byte[] prefix=new byte[Prefix];
            using(var w=new BinaryWriter(new MemoryStream(prefix))) {
                if(start==0) {
                    w.Write((ushort)0x4949);
                    if(Big){w.Write((ushort)43); w.Write((ushort)8); w.Write((ushort)0); w.Write(16L);}
                    else{w.Write((ushort)42);w.Write(16u);}
                }
                w.BaseStream.Position=16;
                if(Big)w.Write(15L);else w.Write((ushort)15);
                uint n=1,d=1;
                bool calibrated=false;
                if(v.Pixel.HasValue) {
                    double ppcm=10000.0/v.Pixel.Value;
                    if(ppcm>=0.0001 && ppcm<=uint.MaxValue) {
                        d=(uint)Math.Min(1000000,Math.Floor(uint.MaxValue/ppcm));
                        n=(uint)Math.Round(ppcm*d); calibrated=true;
                    }
                }
                long resolution=Big?((long)d<<32)|n:start+344;
                var software=Encoding.ASCII.GetBytes("SlicePort 1.1.1\0");
                string desc="Xradia "+v.Ext.Substring(1).ToUpperInvariant()+"; Image="+index+"; DataType="+v.Code;
                if(v.Pixel.HasValue) desc+="; PixelSize_um="+v.Pixel.Value.ToString("R",CultureInfo.InvariantCulture);
                byte[] text=Encoding.ASCII.GetBytes(desc+"\0");
                Entry(w,256,4,1,v.Width);
                Entry(w,257,4,1,v.Height);
                Entry(w,258,3,1,v.Code==5?16:32);
                Entry(w,259,3,1,1);
                Entry(w,262,3,1,1);
                Entry(w,270,2,text.Length,start+384);
                Entry(w,273,Big?16:4,1,start+Prefix);
                Entry(w,277,3,1,1);
                Entry(w,278,4,1,v.Height);
                Entry(w,279,4,1,v.Bytes);
                Entry(w,282,5,1,resolution);
                Entry(w,283,5,1,resolution);
                Entry(w,296,3,1,calibrated?3:1);
                Entry(w,305,2,software.Length,start+360);
                Entry(w,339,3,1,v.Code==5?1:3);
                long next=Stack&&index<Last?start+Stride+16:0;
                if(Big)w.Write(next);else w.Write(checked((uint)next));
                w.BaseStream.Position=344; w.Write(n);w.Write(d);
                w.BaseStream.Position=360; w.Write(software);
                w.BaseStream.Position=384; w.Write(text);
            }
            dest.Write(prefix,0,Prefix);
        }
        public void FinishPage(FileStream dest) {
            int pad=(int)(Stride-Prefix-v.Bytes);
            for(int i=0;i<pad;i++) dest.WriteByte(0);
        }
        public string Summary(int done,bool complete) {
            var t=new StringBuilder();
            t.AppendLine("SlicePort  |  Xradia → TIFF");
            t.AppendLine("源文件 = "+Path.GetFileName(v.PathName));
            t.AppendLine("数据类型 = "+v.Kind+"  /  "+v.Dtype+"  /  DataType "+v.Code);
            t.AppendLine("宽 × 高 = "+v.Width+" × "+v.Height);
            t.AppendLine("原始图像总数 = "+v.Count);
            t.AppendLine("导出范围 = "+First+" – "+Last+"（包含两端，原始编号从 1 开始）");
            t.AppendLine("格式 = "+Format+"，无压缩，小端序");
            t.AppendLine("状态 = "+(complete?"完成":"未完成")+"，已保存 "+done+" / "+Count);
            if(done>0)t.AppendLine("已保存范围 = "+First+" – "+(First+done-1));
            t.AppendLine("ImageInfo/PixelSize (µm) = "+(v.Pixel.HasValue?v.Pixel.Value.ToString("R",CultureInfo.InvariantCulture):"未提供"));
            if(v.Scale.HasValue)t.AppendLine("AbsorptionScaleFactor = "+v.Scale.Value.ToString("R",CultureInfo.InvariantCulture));
            if(v.Offset.HasValue)t.AppendLine("AbsorptionScaleOffset = "+v.Offset.Value.ToString("R",CultureInfo.InvariantCulture));
            t.AppendLine("按源文件的图像编号、行列顺序原样导出。未翻转、归一化或换算吸收系数。");
            if(v.Ext==".txrm")t.AppendLine("输入为投影序列，未执行平场校正或三维重构。");
            return t.ToString();
        }
    }
}
