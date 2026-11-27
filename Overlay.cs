using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Runtime.InteropServices;
namespace IslandGuide {
static class Windows {
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    public static bool BelongsTo(IntPtr hwnd,int pid){
        uint owner;return hwnd!=IntPtr.Zero && GetWindowThreadProcessId(hwnd,out owner)!=0 && owner==(uint)pid;
    }
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32")] public static extern bool SetProcessDPIAware();
    [DllImport("user32")] static extern bool GetClientRect(IntPtr hwnd,out RECT rect);
    [DllImport("user32")] static extern bool ClientToScreen(IntPtr hwnd,ref Point p);
    [StructLayout(LayoutKind.Sequential)]struct RECT {public int L,T,R,B;}
    public static Rectangle Client(IntPtr hwnd){RECT r;Point p=Point.Empty;if(!GetClientRect(hwnd,out r)||!ClientToScreen(hwnd,ref p))return Rectangle.Empty;return new Rectangle(p,new Size(r.R,r.B));}
}
sealed class Stroke {
    public PointF A,B;public bool secondary,first,arrow;
}
sealed class Overlay:Form {
    public List<Stroke> Lines=new List<Stroke>();public string Caption="";
    public PointF? Marker; public string MarkerText="";
    readonly Color key=Color.FromArgb(1,2,3);
    public Overlay(){FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;TopMost=true;BackColor=key;TransparencyKey=key;DoubleBuffered=true;AutoScaleMode=AutoScaleMode.None;}
    protected override bool ShowWithoutActivation{get{return true;}}
    protected override CreateParams CreateParams{get{var cp=base.CreateParams;cp.ExStyle|=0x20|0x08000000|0x80|0x80000;return cp;}}
    protected override void WndProc(ref Message m){if(m.Msg==0x84){m.Result=(IntPtr)(-1);return;}base.WndProc(ref m);}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        foreach(var s in Lines){
            var color=s.secondary?Color.FromArgb(255,200,130):Color.FromArgb(73,255,213);
            using(var border=new Pen(Color.FromArgb(28,43,46),5))using(var ink=new Pen(color,2.6f)){
                g.DrawLine(border,s.A,s.B);g.DrawLine(ink,s.A,s.B);
                if(s.first){g.DrawEllipse(border,s.A.X-6,s.A.Y-6,12,12);g.DrawEllipse(ink,s.A.X-6,s.A.Y-6,12,12);}
                float dx=s.B.X-s.A.X,dy=s.B.Y-s.A.Y;double len=Math.Sqrt(dx*dx+dy*dy);
                if(s.arrow&&len>13){dx/=(float)len;dy/=(float)len;var mid=new PointF((s.A.X+s.B.X)/2,(s.A.Y+s.B.Y)/2);
                g.DrawLines(ink,new[]{new PointF(mid.X-5*dx+3*dy,mid.Y-5*dy-3*dx),mid,new PointF(mid.X-5*dx-3*dy,mid.Y-5*dy+3*dx)});}
            }
        }
        if(Marker.HasValue){PointF p=Marker.Value;using(var pen=new Pen(Color.Gold,3))g.DrawEllipse(pen,p.X-10,p.Y-10,20,20);DrawLabel(g,MarkerText,p.X+14,p.Y-14);}
        if(!String.IsNullOrEmpty(Caption))DrawLabel(g,Caption,14,14);
    }
    void DrawLabel(Graphics g,string text,float x,float y){var size=g.MeasureString(text,Font,Math.Max(200,Width-40));var rect=new RectangleF(Math.Max(2,Math.Min(x,Width-size.Width-20)),Math.Max(2,Math.Min(y,Height-size.Height-10)),size.Width+16,size.Height+8);g.FillRectangle(Brushes.Black,rect);g.DrawString(text,Font,Brushes.White,new RectangleF(rect.X+8,rect.Y+4,rect.Width-12,rect.Height));}
}
public static class Surface {
    public static bool At(float[][] triangles,double u,double v,out V p){
        p=new V();if(triangles==null)return false;
        foreach(var t in triangles){
            double a=t[5]-t[0],b=t[6]-t[1],c=t[10]-t[0],d=t[11]-t[1],det=a*d-b*c;
            if(Math.Abs(det)<1e-10)continue;
            double x=((u-t[0])*d-(v-t[1])*c)/det,y=(a*(v-t[1])-b*(u-t[0]))/det;
            if(x<-.001||y<-.001||x+y>1.001)continue;
            V orig=V.At(t,2);p=orig+(V.At(t,7)-orig)*x+(V.At(t,12)-orig)*y;return true;
        }return false;
    }
}
}

