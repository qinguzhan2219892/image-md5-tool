using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace ImageCopy {
    // Positions below refer to the input. Only container fields are edited.
    internal sealed class Change {
        internal long Position;
        internal int Remove;
        internal byte[] Data;
        internal Change(long at, int remove, byte[] add) { Position=at; Remove=remove; Data=add; }
    }
    internal sealed class Plan {
        internal string Kind, Extension;
        internal readonly List<Change> Changes = new List<Change>();
        internal Plan(string kind, string extension) { Kind=kind; Extension=extension; }
        internal void Add(long at, byte[] bytes) { Changes.Add(new Change(at,0,bytes)); }
        internal void Put(long at, byte[] bytes) { Changes.Add(new Change(at,bytes.Length,bytes)); }
        internal long Check(long inputLength) {
            long cursor=0, len=inputLength;
            foreach (Change c in Changes) {
                if(c.Position<cursor || c.Position>inputLength-c.Remove) throw new InvalidDataException("图片数据位置异常。");
                cursor=checked(c.Position+c.Remove);
                len=checked(len-c.Remove+c.Data.Length);
            }
            return len;
        }
    }

    // Small read cache, including for long GIF sub-block chains. No raster allocation.
    internal sealed class Probe {
        readonly Stream file;
        readonly byte[] block;
        readonly CancellationToken token;
        internal readonly long Length;
        long start=-1;
        int size;
        internal Probe(Stream f, byte[] cache, CancellationToken cancel) {
            file=f; block=cache; Length=f.Length; token=cancel;
        }
        internal void Range(long pos, long count) {
            if (pos<0 || count<0 || pos>Length-count) throw new InvalidDataException("图片内容不完整，可能已截断。");
        }
        internal byte B(long pos) {
            long diff=pos-start;
            if (diff<0 || diff>=size) {
                Range(pos,1);
                token.ThrowIfCancellationRequested();
                start=pos; diff=0;
                file.Position=pos;
                size=file.Read(block,0,(int)Math.Min(block.Length,Length-pos));
                if(size==0)throw new EndOfStreamException();
            }
            return block[(int)diff];
        }
        internal void Cancel() { token.ThrowIfCancellationRequested(); }
        internal bool Is(long p,string ascii) {
            if(p<0 || p>Length-ascii.Length) return false;
            for(int i=0;i<ascii.Length;i++) if(B(p+i)!=ascii[i])return false;
            return true;
        }
        internal ushort U16(long p,bool le) {
            int a=B(p),b=B(p+1);
            return (ushort)(le ? a|(b<<8) : (a<<8)|b);
        }
        internal uint U32(long p,bool le) {
            uint a=U16(p,le), b=U16(p+2,le);
            return le ? a|(b<<16) : (a<<16)|b;
        }
        internal long U64(long p,bool le) {
            long a=U32(p,le),b=U32(p+4,le);
            long n=le ? a|(b<<32) : (a<<32)|b;
            if(n<0) throw new InvalidDataException("图片的偏移量无效。");
            return n;
        }
    }

    internal static class ImageFormats {
        internal const string Filter="*.jpg;*.jpeg;*.jpe;*.jfif;*.png;*.apng;*.webp;*.gif;*.bmp;*.tif;*.tiff;*.avif;*.heic;*.heif";
        static readonly Dictionary<string,string> Extensions = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
            {".jpg","JPEG"},{".jpeg","JPEG"},{".jfif","JPEG"},{".jpe","JPEG"},{".png","PNG"},{".apng","PNG"},
            {".gif","GIF"},{".webp","WebP"},{".bmp","BMP"},{".tif","TIFF"},{".tiff","TIFF"},
            {".avif","AVIF"},{".heic","HEIF"},{".heif","HEIF"}
        };
        internal static bool Supported(string name) { return Extensions.ContainsKey(Path.GetExtension(name)); }
        internal static string OutputName(string name, Plan plan) {
            string ext=Path.GetExtension(name), kind;
            if(Extensions.TryGetValue(ext,out kind) && plan.Kind==kind) return name;
            return Path.ChangeExtension(name,plan.Extension);
        }
        const string Id="ImageCopy.v1\0";
        static byte[] A(string s){return Encoding.ASCII.GetBytes(s);}
        static byte[] N(uint n, bool le) {
            byte[] b=BitConverter.GetBytes(n);
            if(BitConverter.IsLittleEndian!=le)Array.Reverse(b);
            return b;
        }
        static byte[] Cat(params byte[][] parts) {
            int size=0; foreach(byte[] a in parts)size+=a.Length;
            var arr=new byte[size]; int i=0;
            foreach(byte[] a in parts){Buffer.BlockCopy(a,0,arr,i,a.Length);i+=a.Length;}
            return arr;
        }
        static void Valid(bool ok, string reason) { if(!ok)throw new InvalidDataException(reason); }
        internal static Plan Inspect(Stream file, byte[] cache, CancellationToken token) {
            Probe r=new Probe(file,cache,token);
            Valid(r.Length>=8,"文件为空或过短，无法读取图片。");
            Guid id=Guid.NewGuid();
            byte[] tag=Cat(A(Id),id.ToByteArray());
            if(r.U16(0,false)==0xffd8) return Jpeg(r,tag);
            if(r.U32(0,false)==0x89504e47 && r.U32(4,false)==0x0d0a1a0a) return Png(r,id.ToByteArray());
            if(r.Is(0,"GIF89a") || r.Is(0,"GIF87a")) return Gif(r,id);
            if(r.Is(0,"RIFF") && r.Is(8,"WEBP")) return WebP(r,id.ToByteArray());
            if(r.Is(0,"BM")) return Bmp(r,Cat(A("ImgCp01\0"),id.ToByteArray()));
            if(r.Is(0,"II") || r.Is(0,"MM"))return Tiff(r,tag);
            if(r.Is(4,"ftyp"))return IsoImage(r,tag);
            throw new InvalidDataException("未识别到支持的图片格式，请检查文件内容。");
        }

        static Plan Jpeg(Probe r, byte[] tag) {
            var plan=new Plan("JPEG",".jpg");
            byte[] segment=Cat(new byte[]{255,239,0,(byte)(tag.Length+2)},tag);
            long pos=2, insert=-1; bool foundFrame=false, replace=false;
            // Keep the JFIF / Exif lead-in. Insert before MPF so relative MP offsets remain intact.
            while(pos<r.Length) {
                r.Cancel();
                long markerStart=pos;
                Valid(r.B(pos++)==255,"JPEG 标记无效。");
                while(r.B(pos)==255)pos++;
                byte m=r.B(pos++);
                Valid(m!=0 && m!=0xd8 && m!=0xd9 && (m<0xd0 || m>0xd7),"JPEG 数据段不完整。");
                if(m==1)continue;
                int n=r.U16(pos,false);
                Valid(n>=2,"JPEG 数据段长度无效。"); r.Range(pos,n);
                if(insert<0 && m!=0xe0 && m!=0xe1)insert=markerStart;
                if(m==0xef && n==tag.Length+2 && r.Is(pos+2,Id)) {
                    insert=pos-2; replace=true;
                }
                if(m>=0xc0 && m<=0xcf && m!=0xc4 && m!=0xc8 && m!=0xcc) {
                    Valid(n>=8 && r.U16(pos+5,false)>0,"JPEG 图片尺寸无效。");foundFrame=true;
                }
                if(m==0xda) {
                    Valid(foundFrame && n>=6 && r.Length>pos+n+2,"JPEG 缺少有效图像数据。");
                    bool eoi=r.U16(r.Length-2,false)==0xffd9;
                    if(!eoi) {
                        for(long i=pos+n;i<r.Length-1;i++) {
                            if(r.B(i)==255 && r.B(i+1)==217) {eoi=true;break;}
                        }
                    }
                    Valid(eoi,"JPEG 缺少结束标记，可能已截断。");
                    if(replace)plan.Put(insert,segment);else plan.Add(insert,segment);
                    return plan;
                }
                pos+=n;
            }
            throw new InvalidDataException("JPEG 缺少扫描数据。");
        }

        static readonly uint[] CrcTable=MakeCrcTable();
        static uint[] MakeCrcTable() {
            var table=new uint[256];
            for(uint i=0;i<256;i++) {
                uint c=i; for(int j=0;j<8;j++)c=(c&1)!=0?0xedb88320u^(c>>1):c>>1;
                table[i]=c;
            }
            return table;
        }
        static Plan Png(Probe r, byte[] id) {
            var plan=new Plan("PNG",".png");
            byte[] body=Cat(A("icPy"),A("IC01"),id);
            uint crc=0xffffffff;
            foreach(byte b in body)crc=CrcTable[(crc^b)&255]^(crc>>8);
            byte[] chunk=Cat(N((uint)(body.Length-4),false),body,N(~crc,false));
            long p=8, replace=-1; bool pixels=false;
            while(p<r.Length) {
                r.Cancel(); uint n=r.U32(p,false);
                Valid(n<=int.MaxValue,"PNG 数据块长度无效。");
                r.Range(p,n+12L);
                if(p==8)Valid(n==13 && r.Is(p+4,"IHDR") && r.U32(p+8,false)>0 && r.U32(p+12,false)>0,"PNG 文件头不完整。");
                if(r.Is(p+4,"IDAT") && n>0)pixels=true;
                if(r.Is(p+4,"icPyIC01") && n==20)replace=p;
                // Check the stored CRC of each input chunk, including the compressed image data.
                uint check=0xffffffff;
                for(long j=p+4;j<p+8L+n;j++)check=CrcTable[(check^r.B(j))&255]^(check>>8);
                Valid((~check)==r.U32(p+8L+n,false),"PNG 数据校验失败，文件可能已损坏。");
                if(r.Is(p+4,"IEND")) {
                    Valid(pixels && n==0,"PNG 缺少有效图像数据。");
                    if(replace<0)plan.Add(p,chunk);else plan.Put(replace,chunk);
                    return plan;
                }
                p+=n+12L;
            }
            throw new InvalidDataException("PNG 缺少结束标记。");
        }

        static Plan Gif(Probe r, Guid id) {
            var plan=new Plan("GIF",".gif");
            Valid(r.U16(6,true)!=0 && r.U16(8,true)!=0,"GIF 图片尺寸无效。");
            byte flags=r.B(10); long p=13, replace=-1; bool pixels=false;
            if((flags&128)!=0)p+=6<<(flags&7);
            byte[] note=A("ImageCopy.v1="+id.ToString("N"));
            byte[] ext=Cat(new byte[]{33,254,(byte)note.Length},note,new byte[]{0});
            if(r.Is(0,"GIF87a")) plan.Put(4,new byte[]{57});
            while(p<r.Length) {
                r.Cancel();
                byte b=r.B(p++);
                if(b==0x3b) {
                    Valid(pixels,"GIF 不包含图像帧。");
                    if(replace<0)plan.Add(p-1,ext);else plan.Put(replace,ext);
                    return plan;
                }
                if(b==0x21) {
                    byte label=r.B(p++);
                    if(label==0xfe && r.B(p)==note.Length && r.Is(p+1,"ImageCopy.v1=") && r.B(p+1+note.Length)==0)replace=p-2;
                } else if(b==0x2c) {
                    Valid(r.U16(p+4,true)>0 && r.U16(p+6,true)>0,"GIF 帧尺寸无效。");
                    byte f=r.B(p+8);p+=9;
                    if((f&128)!=0)p+=6<<(f&7);
                    Valid(r.B(p)<=8 && r.B(p)>0 && r.B(p+1)>0,"GIF 帧数据无效。");p++;pixels=true;
                } else if(b==0)continue;
                else throw new InvalidDataException("GIF 数据块无效。");
                for(;;){int count=r.B(p++);if(count==0)break;p+=count;}
            }
            throw new InvalidDataException("GIF 缺少结束标记。");
        }

        static Plan WebP(Probe r, byte[] id) {
            var plan=new Plan("WebP",".webp");
            long end=8L+r.U32(4,true);
            Valid(end<=r.Length && end>20 && (end&1)==0,"WebP 文件长度无效。");
            long replace=-1,p=12;int width=0,height=0,flags=0;
            bool extended=false,hasImage=false,animated=false;
            while(p<end) {
                r.Cancel(); r.Range(p,8);
                uint n=r.U32(p+4,true);long next=p+8L+n+(n&1);long body=p+8;
                Valid(next<=end,"WebP 数据块已截断。");
                if(r.Is(p,"VP8X")) {
                    Valid(p==12 && n>=10,"WebP 扩展头无效。");extended=true;
                } else if(r.Is(p,"VP8 ")) {
                    Valid(n>=10 && r.B(body+3)==0x9d && r.U16(body+4,false)==0x012a,"WebP 帧头无效。");
                    width=r.U16(body+6,true)&0x3fff;
                    height=r.U16(body+8,true)&0x3fff;
                    hasImage=true;
                } else if(r.Is(p,"VP8L")) {
                    Valid(n>=5 && r.B(body)==47,"WebP 无损帧头无效。");
                    uint bits=r.U32(body+1,true);
                    width=1+(int)(bits&0x3fff);height=1+(int)((bits>>14)&0x3fff);
                    if((bits&0x10000000)!=0)flags|=16;
                    hasImage=true;
                } else if(r.Is(p,"ANMF") && n>=24) { animated=true;hasImage=true; }
                else if(r.Is(p,"ALPH"))flags|=16;
                else if(r.Is(p,"ICCP"))flags|=32;
                else if(r.Is(p,"EXIF"))flags|=8;
                else if(r.Is(p,"XMP "))flags|=4;
                else if(r.Is(p,"icPy") && n==20 && r.Is(body,"IC01"))replace=p;
                p=next;
            }
            Valid(hasImage && ((animated && extended) || (width>0 && height>0)),"WebP 缺少有效图像帧。");
            byte[] chunk=Cat(A("icPy"),N(20,true),A("IC01"),id);
            long newLength=end-8+(extended?0:18)+(replace<0?chunk.Length:0);
            Valid(newLength<=0xfffffff6L,"WebP 体积超出格式限制。");
            plan.Put(4,N((uint)newLength,true));
            if(!extended) {
                byte[] x=Cat(A("VP8X"),N(10,true),new byte[10]);
                x[8]=(byte)flags;
                for(int i=0;i<3;i++) {
                    x[12+i]=(byte)((width-1)>>(8*i));
                    x[15+i]=(byte)((height-1)>>(8*i));
                }
                plan.Add(12,x);
            }
            if(replace<0)plan.Add(end,chunk);else plan.Put(replace,chunk);
            return plan;
        }

        static Plan Bmp(Probe r, byte[] tag) {
            var plan=new Plan("BMP",".bmp");
            long offset=r.U32(10,true);
            uint dib=r.U32(14,true);
            Valid(dib==40 || dib==52 || dib==56 || dib==108 || dib==124 || dib==12,"此 BMP 文件头暂不支持。");
            Valid(offset>=14L+dib && offset<r.Length,"BMP 像素位置无效。");
            bool core=dib==12;
            long w=core ? (long)r.U16(18,true):(long)(int)r.U32(18,true);
            long h=core ? (long)r.U16(20,true):Math.Abs((long)(int)r.U32(22,true));
            int bpp=r.U16(core?24:28,true);
            uint compression=core ? 0:r.U32(30,true);
            Valid(w>0 && h>0 && (bpp==1 || bpp==2 || bpp==4 || bpp==8 || bpp==16 || bpp==24 || bpp==32) && r.U16(core?22:26,true)==1,"BMP 尺寸或颜色深度无效。");
            if(compression==0 || compression==3 || compression==6) {
                long rowBytes=((w*bpp+31)/32)*4;
                Valid((r.Length-offset)/rowBytes>=h,"BMP 像素数据已截断。");
            } else {
                Valid(compression==1 || compression==2,"此 BMP 压缩方式暂不支持。");
                r.Range(offset,r.U32(34,true));
            }
            // Put a word-aligned gap before the pixel array, never inside its rows.
            uint palette=core?0:r.U32(46,true);
            if(palette==0 && bpp<=8)palette=(uint)(1<<bpp);
            long min=14L+dib+palette*(core?3L:4L)+((dib==40 && compression==3)?12:((dib==40 && compression==6)?16:0));
            Valid(offset>=min,"BMP 调色板不完整。");
            if(offset>=min+tag.Length && r.Is(offset-tag.Length,"ImgCp01\0")) {
                plan.Put(offset-tag.Length,tag);
                return plan;
            }
            Valid(r.Length+tag.Length<=uint.MaxValue,"BMP 体积超出格式限制。");
            plan.Put(2,N((uint)(r.Length+tag.Length),true));
            plan.Put(10,N((uint)(offset+tag.Length),true));
            if(dib==124 && (r.U32(70,true)==0x4d424544 || r.U32(70,true)==0x4c494e4b)) {
                uint icc=r.U32(126,true);
                r.Range(icc+14L,r.U32(130,true));
                if(icc+14L>=offset)plan.Put(126,N((uint)(icc+tag.Length),true));
            }
            plan.Add(offset,tag);
            return plan;
        }

        static Plan Tiff(Probe r, byte[] tag) {
            bool le=r.Is(0,"II"); int ver=r.U16(2,le);
            Valid(ver==42 || ver==43,"TIFF 文件头无效。");
            bool big=ver==43;
            if(big)Valid(r.U16(4,le)==8 && r.U16(6,le)==0,"BigTIFF 文件头无效。");
            long first=big?r.U64(8,le):r.U32(4,le);
            Valid(first>=(big?16:8),"TIFF 缺少图像目录。");
            long count=big?r.U64(first,le):r.U16(first,le);
            int size=big?20:12;
            Valid(count>0 && count<=65536,"TIFF 图像目录无效。");
            long start=first+(big?8:2);r.Range(start,count*size+(big?8:4));
            bool width=false,height=false,offset=false;
            for(int i=0;i<count;i++) {
                int key=r.U16(start+i*size,le);
                if(key==256)width=true;
                if(key==257)height=true;
                if(key==273 || key==324 || key==513)offset=true;
            }
            Valid(width && height && offset,"TIFF 图像目录缺少必要字段。");
            // TIFF addresses data by offsets. Reserve non-referenced storage after all image data.
            // Existing IFD entries, offsets, private tags, pages and GeoTIFF references stay unchanged.
            var plan=new Plan("TIFF",".tif");
            byte[] trailer=Cat(A("TIFF-"),tag,new byte[]{0,0});
            Valid(big || r.Length+trailer.Length<=uint.MaxValue,"TIFF 体积超出格式限制。");
            plan.Add(r.Length,trailer);
            return plan;
        }

        static Plan IsoImage(Probe r, byte[] tag) {
            long p=0,replace=-1;
            bool avif=false,heif=false,metadata=false,payload=false;
            byte[] free=Cat(N((uint)(8+tag.Length),false),A("free"),tag);
            long openEnded=-1;
            while(p<r.Length) {
                r.Cancel();r.Range(p,8);
                long n=r.U32(p,false); int head=8;
                if(n==1){head=16;n=r.U64(p+8,false);}
                else if(n==0){n=r.Length-p;openEnded=p;Valid(n<=uint.MaxValue,"图像数据块过大。");}
                Valid(n>=head,"图像容器中的数据块长度无效。");r.Range(p,n);
                if(p==0) {
                    Valid(n>=head+8 && n<=1024*1024 && (n&3)==0,"图像文件类型信息无效。");
                    for(long i=p+head;i<p+n;i+=4) {
                        if(i==p+head+4)continue;
                        if(r.Is(i,"avif") || r.Is(i,"avis"))avif=true;
                        if(r.Is(i,"heic")||r.Is(i,"heix")||r.Is(i,"hevc")||r.Is(i,"hevx")||r.Is(i,"mif1")||r.Is(i,"msf1"))heif=true;
                    }
                } else if(r.Is(p+4,"meta") || r.Is(p+4,"moov"))metadata=true;
                else if(r.Is(p+4,"mdat") && n>head)payload=true;
                else if(r.Is(p+4,"free") && n==free.Length && head==8 && r.Is(p+8,Id))replace=p;
                p+=n;
            }
            Valid((avif || heif) && metadata && payload,"未找到完整的 HEIF 或 AVIF 图像数据。");
            var plan=avif ? new Plan("AVIF",".avif") : new Plan("HEIF",".heic");
            if(replace<0) {
                if(openEnded>=0)plan.Put(openEnded,N((uint)(r.Length-openEnded),false));
                plan.Add(r.Length,free);
            } else plan.Put(replace,free);
            return plan;
        }
    }
}
