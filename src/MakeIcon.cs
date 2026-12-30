using System;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
class MakeIcon {
    [STAThread] static void Main(){
        int[] sizes={16,20,24,32,40,48,64,96,128,256};
        using(var stream=new FileStream("Picture.ico",FileMode.Create,FileAccess.ReadWrite))
        using(var binary=new BinaryWriter(stream)){
            binary.Write((ushort)0);binary.Write((ushort)1);binary.Write((ushort)sizes.Length);
            int cur=6+16*sizes.Length, i=0;
            foreach(int n in sizes){
                FrameworkElement v;
                using(var f=File.OpenRead("Logo.xaml"))v=(FrameworkElement)XamlReader.Load(f);
                v.Measure(new Size(n,n));v.Arrange(new Rect(0,0,n,n));v.UpdateLayout();
                var bmp=new RenderTargetBitmap(n,n,96,96,PixelFormats.Pbgra32);bmp.Render(v);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
                using(var data=new MemoryStream()){
                    png.Save(data);
                    binary.Seek(6+16*i,SeekOrigin.Begin);
                    binary.Write((byte)n);binary.Write((byte)n);binary.Write((byte)0);binary.Write((byte)0);
                    binary.Write((ushort)1);binary.Write((ushort)32);binary.Write((int)data.Length);binary.Write(cur);
                    binary.Seek(cur,SeekOrigin.Begin);binary.Write(data.ToArray());cur+=(int)data.Length;
                }
                i++;
            }
        }
    }
}
