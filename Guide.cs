using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Drawing;

namespace IslandGuide{
sealed class Guide:Form{
    readonly Item[] all=Catalog.Load();readonly Dictionary<int,Item> byId;
    Dictionary<int,bool?> status=new Dictionary<int,bool?>();
    readonly Overlay hud=new Overlay(); readonly System.Windows.Forms.Timer clock=new System.Windows.Forms.Timer{Interval=30};
    readonly Label message=new Label(); readonly Button listButton=new Button(); readonly bool[] keys=new bool[3];
    readonly bool[] registered=new bool[3],pending=new bool[3];bool shortcutsActive;
    Game game; IntPtr window; long manager; long lastAttach,lastSync,lastCheck,lastProgress;int mode,generation;
    Item target,pinned; int variant;PanelGraph graph; int[] path;string notice="",answerLabel="";long until;bool tracking,unbound;
    sealed class Answer{public PanelGraph graph;public int[] path;public string message;}
    static readonly int[][] choiceRows={new[]{0xc80,0xca1,0xcb9},new[]{0xc22,0xc59,0xc68}};
    CancellationTokenSource cancel;Task<Answer> search;ListForm list;Item answerBoard;PanelGraph answerGraph;
    static long Now{get{return DateTime.UtcNow.Ticks/TimeSpan.TicksPerMillisecond;}}
    public Guide(){
        byId=all.ToDictionary(x=>x.id);
        Text="见证者 · 岛屿解题助手";Size=new Size(510,235);MinimumSize=Size;StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",10);hud.Font=Font;
        var title=new Label{Text="岛屿解题助手",Font=new Font(Font.FontFamily,17,FontStyle.Bold),AutoSize=true,Location=new Point(18,15)};
        message.SetBounds(20,57,455,35);message.Text="正在查找游戏窗口…";
        var how=new Label{Text="F8  显示 / 隐藏答案      F7  切换路线      F9  收集清单",Location=new Point(20,98),AutoSize=true};
        listButton.Text="查看收集清单";listButton.SetBounds(20,135,145,33);listButton.Click+=(s,e)=>OpenList();
        Controls.AddRange(new Control[]{title,message,how,listButton});
        clock.Tick+=(s,e)=>Tick();clock.Start();
        FormClosed+=(s,e)=>{clock.Stop();SetShortcuts(false);Reset();hud.Dispose();if(list!=null)list.Dispose();if(game!=null)game.Dispose();};
    }
    void Reset(){if(cancel!=null){cancel.Cancel();cancel.Dispose();cancel=null;}search=null;graph=null;answerGraph=null;answerBoard=null;path=null;target=null;tracking=false;unbound=false;notice="";answerLabel="";hud.Hide();}
    void Say(string msg){notice=msg;until=Now+2600;}
    void Detach(){SetShortcuts(false);Reset();if(game!=null)game.Dispose();game=null;window=IntPtr.Zero;status.Clear();manager=0;pinned=null;}
    void SetShortcuts(bool active){
        if(shortcutsActive==active)return;
        shortcutsActive=active;
        for(int k=0;k<3;k++){
            if(active)registered[k]=Windows.RegisterHotKey(Handle,k+1,0x4000,(uint)(0x76+k));
            else if(registered[k]){Windows.UnregisterHotKey(Handle,k+1);registered[k]=false;}
            pending[k]=false;keys[k]=false;
        }
    }
    protected override void WndProc(ref Message m){
        if(m.Msg==0x312){
            int k=m.WParam.ToInt32()-1;
            if(k>=0&&k<3&&shortcutsActive&&game!=null &&
               (Windows.BelongsTo(Windows.GetForegroundWindow(),game.Process.Id)||list!=null&&!list.IsDisposed&&list.ContainsFocus))pending[k]=true;
            return;
        }
        base.WndProc(ref m);
    }
    void Tick(){
        try{
            if(game==null){
                if(Now-lastAttach<1000)return;lastAttach=Now;
                var procs=Process.GetProcessesByName("witness64_d3d11");
                var p=procs.FirstOrDefault(x=>x.MainWindowHandle!=IntPtr.Zero);
                foreach(var extra in procs.Where(x=>x!=p))extra.Dispose();
                if(p==null){message.Text="等待 Steam 64 位《见证者》启动";return;}
                try{game=Game.Open(p);}catch{p.Dispose();throw;}
                window=p.MainWindowHandle;
            }
            if(game.Process.HasExited){Detach();return;}
            var foreground=Windows.GetForegroundWindow();
            bool focused=Windows.BelongsTo(foreground,game.Process.Id);
            if(focused)window=foreground;
            bool onList=list!=null&&!list.IsDisposed&&list.ContainsFocus;
            SetShortcuts(focused||onList);
            var press=new bool[3];
            for(int k=0;k<3;k++){
                bool down=shortcutsActive&&!registered[k]&&Windows.GetAsyncKeyState(0x76+k)<0;
                press[k]=pending[k]||down&&!keys[k];pending[k]=false;keys[k]=down;
            }
            if(press[2]&&(focused||onList)){if(onList)list.Close();else OpenList();return;}
            game.Refresh();
            if(manager!=game.Manager||generation!=game.Generation){Reset();manager=game.Manager;generation=game.Generation;status.Clear();pinned=null;lastSync=0;}
            mode=game.Int(game.Base+0x62d5c4);
            if(lastSync==0 || Now-lastSync>2500 && (list!=null&&!list.IsDisposed&&list.Visible)){Sync();}
            message.Text="已连接 Steam 64 位游戏 · 回到游戏后按 F8";
            if(!focused || game.Float(game.Base+0x61e994)>.05 || mode==3){
                if(target!=null||hud.Visible)Reset();return;
            }
            var bounds=Windows.Client(window);if(bounds.Width<64||bounds.Height<64){Reset();return;}
            if(hud.Bounds!=bounds)hud.Bounds=bounds;var camera=game.View();
            if(tracking && mode!=2 && Now-lastCheck>150){
                lastCheck=Now;
                if(game.Active>=0 && byId.ContainsKey(game.Active) && byId[game.Active].kind!="ep" || game.Active<0 && mode==0 && Pick(camera,bounds.Size)!=null)Reset();
            }
            if(tracking && target!=null && Now-lastProgress>350){
                lastProgress=Now;bool? previous;status.TryGetValue(target.id,out previous);
                bool? done;if(target.kind=="obelisk"){Sync();status.TryGetValue(target.id,out done);}else done=game.Done(target);
                if(done==true&&previous!=true){if(pinned==target)pinned=null;Reset();Say("目标已完成");}else status[target.id]=done;
            }
            if(press[1]){
                if(target!=null||Now<until && notice!=""){Reset();until=0;return;}
                Sync();Select(camera,bounds.Size);
            }
            if(press[0]&&target!=null&&!tracking){variant++;SetPath();}
            if(target!=null&&!tracking){
                if(mode==2 || game.Active>=0 && game.Active!=target.id && !(target.kind=="input" && byId.ContainsKey(game.Active)&&byId[game.Active].kind=="film")){Reset();return;}
                if(!unbound&&game.Active<0){Reset();return;}
                if(unbound && game.Active==target.id)unbound=false;
                if(Now-lastCheck>150){
                    lastCheck=Now;
                    if(unbound && game.Active<0 && Pick(camera,bounds.Size)!=target){Reset();return;}
                    if(graph!=null && target.variable){
                        var current=PanelGraph.Read(game,target.id);if(!graph.Same(current)||answerBoard!=null&&!answerGraph.Same(PanelGraph.Read(game,answerBoard.id))){Reset();Say("题面已更新，请按 F8 查看本轮答案。");}
                    }
                }
            }
            if(search!=null&&search.IsCompleted){try{
                var answer=search.GetAwaiter().GetResult();
                if(target.variable && answer.graph!=null&&!answer.graph.Same(PanelGraph.Read(game,answer.graph.id))){Reset();Say("题面已更新，请按 F8 查看本轮答案。");return;}
                path=answer.path;answerLabel=answer.message;
                if(answer.graph!=null && answer.graph.id!=target.id){answerBoard=byId[answer.graph.id];answerGraph=answer.graph;answerLabel="请画"+answerBoard.Title;}
                if(target.id==0xc09&&path!=null)answerLabel+=" · 记住地图上两个圆点的位置";
            }catch(Exception e){answerLabel=e.Message;}search=null;}
            Draw(camera,bounds.Size);
        }catch(Exception e){
            if(e is OutOfMemoryException)throw;
            Reset();message.Text=e.Message;lastSync=0;
            if(status.Count>0){status=new Dictionary<int,bool?>();if(list!=null&&!list.IsDisposed)list.UpdateStatus(status);}
            if(game!=null && game.Process.HasExited)Detach();
        }
    }
    void Sync(){
        var next=new Dictionary<int,bool?>();long managerBefore=game.Manager;
        foreach(var i in all){if(i.kind=="input")continue;try{next[i.id]=game.Done(i);}catch(IOException){next[i.id]=null;}}
        foreach(var ob in all.Where(i=>i.kind=="obelisk")){var eps=all.Where(i=>i.kind=="ep"&&i.group==ob.id).Select(i=>next[i.id]).ToArray();next[ob.id]=eps.Length==0?(bool?)null:eps.Contains(false)?false:eps.Contains(null)?(bool?)null:true;}
        if(game.Ptr(game.Base+0x62d0a0)!=managerBefore||game.Int(managerBefore+0x1ac)!=game.Generation||game.Bytes(managerBefore+0x1a8,1)[0]!=0){status.Clear();lastSync=0;return;}
        status=next;lastSync=Now;if(list!=null&&!list.IsDisposed)list.UpdateStatus(status);
    }
    void OpenList(){
        if(list!=null&&!list.IsDisposed){list.Show();list.Activate();return;}
        if(game!=null)try{game.Refresh();Sync();}catch(IOException){status.Clear();}
        Reset();list=new ListForm(all,status,item=>{pinned=item;});
        list.FormClosed+=(s,e)=>{if(window!=IntPtr.Zero)Windows.SetForegroundWindow(window);};
        list.Show();list.Activate();
    }
    Item Pick(Camera cam,Size size){
        PointF cursor=new PointF(game.Float(game.Gesture+0x18)*size.Width,size.Height-game.Float(game.Gesture+0x1c)*size.Width);
        double best=9999;Item hit=null;
        foreach(var i in all.Where(x=>x.surface!=null&&x.kind!="film")){
            if((V.At(i.pos)-cam.Eye).Length>22)continue;
            long ptr=game.Entity(i.owner);if(ptr==0)continue;Pose p=game.Transform(ptr);
            foreach(var tri in i.surface){
                PointF a,b,c;if(!cam.Project(p.Apply(V.At(tri,2)),size,out a)||!cam.Project(p.Apply(V.At(tri,7)),size,out b)||!cam.Project(p.Apply(V.At(tri,12)),size,out c))continue;
                double den=(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);if(Math.Abs(den)<.01)continue;
                double u=((cursor.X-a.X)*(c.Y-a.Y)-(cursor.Y-a.Y)*(c.X-a.X))/den;
                double v=((b.X-a.X)*(cursor.Y-a.Y)-(b.Y-a.Y)*(cursor.X-a.X))/den;
                if(u<-.02||v<-.02||u+v>1.02)continue;
                double dist=(p.Apply(V.At(tri,2))-cam.Eye).Length;if(dist<best){best=dist;hit=i;}break;
            }
        }return hit;
    }
    void Select(Camera cam,Size size){
        Item i=null;bool active=byId.TryGetValue(game.Active,out i);
        if(mode!=2 && (!active || i.kind=="ep"))i=Pick(cam,size);
        if(mode!=2&&i==null&&game.Active<0&&pinned==null){Say("请将游戏光标移到题板上，再按 F8。");return;}
        if(mode==2 || i==null){
            i=pinned;
            if(game.Active>=0 && (i==null||i.points==null||!i.points.Contains(game.Active)))i=all.FirstOrDefault(x=>x.kind=="ep"&&x.points!=null&&x.points.Contains(game.Active))??pinned;
            if(i==null)i=all.Where(x=>x.kind=="ep"&&status.ContainsKey(x.id)&&status[x.id]==false).OrderBy(x=>(V.At(x.view??x.pos)-cam.Eye).Length).FirstOrDefault();
            if(i==null){Say("没有可定位的未完成目标。可用 F9 选择收藏项。");return;}
            target=i;tracking=true;variant=0;return;
        }
        target=i;unbound=game.Active!=i.id;tracking=false;variant=0;
        if(i.kind=="input" && pinned!=null&&pinned.kind=="film")variant=Array.IndexOf(all.Where(x=>x.kind=="film").ToArray(),pinned);
        try{graph=PanelGraph.Read(game,i.id);}catch(IOException){graph=null;}
        SetPath();
    }
    bool Valid(int[] seq){
        if(graph==null||seq==null||seq.Length<2||seq.Any(i=>i<0||i>=graph.flags.Length))return false;
        var edges=new HashSet<long>();for(int i=0;i<graph.A.Length;i++)edges.Add(Edge(graph.A[i],graph.B[i]));
        return (graph.flags[seq[0]]&2)!=0 &&(graph.flags[seq.Last()]&1)!=0 && Enumerable.Range(1,seq.Length-1).All(i=>edges.Contains(Edge(seq[i-1],seq[i])));
    }
    static long Edge(int a,int b){return ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);}
    void SetPath(){
        if(cancel!=null){cancel.Cancel();cancel.Dispose();cancel=null;}search=null;path=null;answerBoard=null;answerGraph=null;
        if(target.name.EndsWith(" Timer")){answerLabel="完成唱片挑战后，游戏会一并计入三个计时器。";return;}
        if(target.floorRoutes!=null && target.floorRoutes.Length!=0){variant%=target.floorRoutes.Length;answerLabel="沿地板标线行走"+(target.floorRoutes.Length>1?" · F7 切换出口":"");return;}
        if(target.kind=="input"){var films=all.Where(i=>i.kind=="film").ToArray();variant%=films.Length;answerLabel="影片图案 · "+films[variant].Title;return;}
        var valid=target.solutions==null?new int[0][]:target.solutions.Where(Valid).ToArray();
        if(valid.Length>0){variant%=valid.Length;path=valid[variant];answerLabel=valid.Length>1?String.Format("路线 {0}/{1} · F7 切换",variant+1,valid.Length):"完整路线";
            if(valid.Select(s=>s.Last()).Distinct().Count()>1){
                int end=path.Last();float x=graph.xy[2*end],y=graph.xy[2*end+1];
                answerLabel+=" · "+(y>.66?"上":y<.34?"下":"")+(x>.66?"右":x<.34?"左":"中")+"出口";
                if(target.id==0x17cc4)answerLabel+=y>.5?" · 电梯上行":" · 电梯下行";
                if(target.id==50035 && end==39)answerLabel+=" · 花坛环境谜题";
            }return;}
        if(target.routes!=null&&target.routes.Length>0&&target.area!="终局挑战"){variant%=target.routes.Length;answerLabel="原版记录路线";return;}
        if(graph==null){answerLabel="此面板尚无可读取的画线题面。";return;}
        if(target.area!="终局挑战" && (graph.style&0x20000000)!=0 && graph.seq.Length==0){answerLabel="此题需要特定场景解法，暂无已核对路线。";return;}
        var boards=new List<PanelGraph>{graph};
        var choice=choiceRows.FirstOrDefault(row=>row.Contains(target.id));
        if(choice!=null)foreach(var id in choice.Where(i=>i!=target.id))try{boards.Add(PanelGraph.Read(game,id));}catch(IOException){}
        cancel=new CancellationTokenSource();var token=cancel.Token;
        answerLabel=choice==null?"正在计算当前题面…":"正在核对本排选板…";
        search=Task.Run(()=>{
            bool timedOut=false;
            foreach(var board in boards){
                token.ThrowIfCancellationRequested();
                try{var solution=new PuzzleSearch(board,token).Solve();if(solution!=null)return new Answer{graph=board,path=solution,message="本轮实时解"};}
                catch(TimeoutException){timedOut=true;}
            }
            return new Answer{message=timedOut?"本轮求解超时，可按 F8 关闭后重试。":"当前题面没有找到满足规则的路线。"};
        },token);
    }
    void Draw(Camera cam,Size size){
        hud.Lines.Clear();hud.Marker=null;hud.Caption="";
        if(target==null){if(Now<until)hud.Caption=notice;else{hud.Hide();return;}}
        else if(tracking){
            if(status.ContainsKey(target.id)&&status[target.id]==true&&pinned==null){Reset();return;}
            var navigation=target.kind=="film"?byId[0x815]:target;
            bool standing=navigation.view!=null&&(V.At(navigation.view)-cam.Eye).Length<3;
            V loc=V.At(standing?navigation.pos:navigation.view??navigation.pos);var dist=(loc-cam.Eye).Length; PointF p;
            bool visible=cam.Project(loc,size,out p)&&p.X>=0&&p.Y>=0&&p.X<size.Width&&p.Y<size.Height;
            if(visible){hud.Marker=p;hud.MarkerText=target.view!=null&&!standing?"观察区":target.kind=="ep"?"图案起点":target.kind=="film"?"放映厅输入板":"目标";}
            var delta=loc-cam.Eye;
            var forward=cam.Corner+cam.H*.5+cam.Vt*.5-cam.Eye;
            double yaw=Math.Atan2(delta.Dot(cam.H)/cam.H.Length,delta.Dot(forward)/forward.Length)*180/Math.PI;
            string bearing=(Math.Abs(yaw)<8?"正前方":(yaw<0?"向左转 ":"向右转 ")+Math.Abs(yaw).ToString("0")+"°")+" · 高差 "+delta.Z.ToString("+0.0;-0.0;0")+" 米";
            hud.Caption=target.area+" · "+target.Title+"   "+dist.ToString("0.0")+" 米   "+bearing;
            if(target.floorRoutes!=null && target.floorRoutes.Length>0)Floor(cam,size,target.floorRoutes[variant%target.floorRoutes.Length]);
            if(target.kind=="ep"){
                hud.Caption+="\n"+target.tip;
                PointF start;bool seesStart=cam.Project(V.At(target.pos),size,out start)&&start.X>=0&&start.X<size.Width&&start.Y>=0&&start.Y<size.Height;
                if(target.recorded && (target.points.Contains(game.Active)||seesStart && (V.At(target.pos)-cam.Eye).Length<65)){
                    if(target.plateRoute)Floor(cam,size,target.pointPos);
                    else{V? prev=null;for(int j=0;j<target.points.Length;j++){long e=game.Entity(target.points[j]);if(e==0){prev=null;continue;}V v=game.Transform(e).Pos;if(prev.HasValue)Line(cam,size,prev.Value,v,j==1,false);prev=v;}}
                    if(!target.points.Contains(game.Active))hud.Caption+=" · 路线预览，移动视角对齐景物";
                }
            }
        }else{
            hud.Caption=target.area+" · "+target.Title+"   "+answerLabel;
            var board=answerBoard??target;var drawingGraph=answerGraph??graph;
            long e=game.Entity(board.owner);Pose pose=e!=0?game.Transform(e):new Pose();
            if(target.floorRoutes!=null && target.floorRoutes.Length>0)Floor(cam,size,target.floorRoutes[variant]);
            else if(target.kind=="input"){var film=all.Where(i=>i.kind=="film").ElementAt(variant);if(film.code!=null)DrawUV(cam,size,pose,board,graph,film.code,false);}
            else if(path!=null && board.surface!=null){
                DrawUV(cam,size,pose,board,drawingGraph,path.Select(i=>new[]{drawingGraph.xy[i*2],drawingGraph.xy[i*2+1]}).ToArray(),false);
                if(drawingGraph.sym.Length==drawingGraph.flags.Length && path.All(i=>drawingGraph.sym[i]>=0&&drawingGraph.sym[i]<drawingGraph.flags.Length))
                    DrawUV(cam,size,pose,board,drawingGraph,path.Select(i=>drawingGraph.sym[i]).Select(i=>new[]{drawingGraph.xy[i*2],drawingGraph.xy[i*2+1]}).ToArray(),true);
            }
        else if(target.routes!=null&&target.routes.Length>0 && !target.variable){
                var row=target.routes[variant%target.routes.Length];var own=game.Transform(game.Entity(target.id));
                for(int j=0;j<row.Length;j++)Line(cam,size,own.Apply(V.At(row[j])),own.Apply(V.At(row[j],3)),j==0,false);
            }
        }
        if(!hud.Visible)hud.Show();hud.Invalidate();
    }
    void DrawUV(Camera cam,Size size,Pose pose,Item board,PanelGraph drawingGraph,float[][] uv,bool secondary){
        for(int j=1;j<uv.Length;j++){
            V a,b;var p=uv[j-1];var q=uv[j];
            if(drawingGraph!=null && drawingGraph.cyl!=0){
                double du=q[0]-p[0],dv=q[1]-p[1];if(Math.Abs(du)>.5)du-=Math.Sign(du);
                int samples=Math.Max(1,(int)Math.Ceiling(Math.Abs(du)*48));
                for(int k=0;k<samples;k++){
                    double t0=(double)k/samples,t1=(double)(k+1)/samples;
                    double u0=p[0]+du*t0,u1=p[0]+du*t1;u0-=Math.Floor(u0);u1-=Math.Floor(u1);
                    if(!Surface.At(board.surface,u0,p[1]+dv*t0,out a)||!Surface.At(board.surface,u1,p[1]+dv*t1,out b))continue;
                    V mid=(a+b)*.5;
                    if(pose.Rotate(new V(mid.X,mid.Y,0)).Dot(cam.Eye-pose.Apply(mid))<=0)continue;
                    Line(cam,size,pose.Apply(a),pose.Apply(b),j==1&&k==0,secondary);
                }continue;
            }
            if(!Surface.At(board.surface,p[0],p[1],out a)||!Surface.At(board.surface,q[0],q[1],out b))continue;
            Line(cam,size,pose.Apply(a),pose.Apply(b),j==1,secondary);
        }
    }
    void Floor(Camera cam,Size size,float[][] positions){
        for(int j=1;j<positions.Length;j++)Line(cam,size,V.At(positions[j-1]),V.At(positions[j]),j==1,false);
    }
    void Line(Camera cam,Size size,V a,V b,bool first,bool secondary){
        PointF p,q;if(cam.Project(a,size,out p)&&cam.Project(b,size,out q))hud.Lines.Add(new Stroke{A=p,B=q,first=first,secondary=secondary,arrow=true});
    }
}
sealed class ListForm:Form{
 readonly Item[] items;Dictionary<int,bool?> state;readonly ListView rows=new ListView();
 readonly ComboBox region=new ComboBox();readonly CheckBox remaining=new CheckBox();readonly Label totals=new Label();readonly Action<Item> select;
 public ListForm(Item[] all,Dictionary<int,bool?> status,Action<Item> choose){
    items=all.Where(i=>i.kind!="input").OrderBy(i=>i.area).ThenBy(i=>i.name).ToArray();state=status;select=choose;
    Text="岛屿收集清单 · F9 关闭";Size=new Size(730,560);StartPosition=FormStartPosition.CenterScreen;TopMost=true;Font=new Font("Microsoft YaHei UI",10);
    totals.Dock=DockStyle.Top;totals.Height=52;totals.Padding=new Padding(8);
    var filter=new FlowLayoutPanel{Dock=DockStyle.Top,Height=42};region.DropDownStyle=ComboBoxStyle.DropDownList;region.Width=180;
    region.Items.Add("全部区域");region.Items.AddRange(items.Select(i=>i.area).Distinct().Cast<object>().ToArray());region.SelectedIndex=0;
    remaining.Text="只看遗漏";remaining.Checked=true;remaining.AutoSize=true;filter.Controls.AddRange(new Control[]{region,remaining});
    rows.View=System.Windows.Forms.View.Details;rows.FullRowSelect=true;rows.Dock=DockStyle.Fill;rows.MultiSelect=false;
    rows.Columns.Add("区域",105);rows.Columns.Add("类别",80);rows.Columns.Add("地点或题板",335);rows.Columns.Add("进度",90);
    var go=new Button{Text="引导至选中目标 · 回到游戏后按 F8",Dock=DockStyle.Bottom,Height=40};
    go.Click+=(s,e)=>Choose();rows.DoubleClick+=(s,e)=>Choose();region.SelectedIndexChanged+=(s,e)=>Render();remaining.CheckedChanged+=(s,e)=>Render();
    Controls.Add(rows);Controls.Add(filter);Controls.Add(totals);Controls.Add(go);Render();
 }
 void Choose(){if(rows.SelectedItems.Count!=1)return;select((Item)rows.SelectedItems[0].Tag);Close();}
 public void UpdateStatus(Dictionary<int,bool?> next){if(state.Count==next.Count&&next.All(p=>state.ContainsKey(p.Key)&&state[p.Key]==p.Value))return;state=next;Render();}
 bool? Done(Item i){bool? val;return state.TryGetValue(i.id,out val)?val:null;}
 string Count(IEnumerable<Item> set){var a=set.ToArray();return a.Count(i=>Done(i)==true)+"/"+a.Length+(a.Any(i=>!Done(i).HasValue)?"*":"");}
 void Render(){
    totals.Text="面板 "+Count(items.Where(i=>i.kind=="panel"||i.kind=="film"))+"    环境 "+Count(items.Where(i=>i.kind=="ep"))+"    方尖碑 "+Count(items.Where(i=>i.kind=="obelisk"))+"    录音 "+Count(items.Where(i=>i.kind=="audio"))+"    影片 "+Count(items.Where(i=>i.kind=="film"))+"\n* 含尚未读取的状态";
    var selected=rows.SelectedItems.Count>0?(Item)rows.SelectedItems[0].Tag:null;
    rows.BeginUpdate();rows.Items.Clear();foreach(var i in items){var done=Done(i);if(remaining.Checked&&done==true||region.SelectedIndex>0&&i.area!=(string)region.SelectedItem)continue;
    var row=new ListViewItem(new[]{i.area,i.kind=="panel"?"面板":i.kind=="film"?"影片":i.kind=="ep"?"环境谜题":i.kind=="audio"?"录音":"方尖碑",i.Title,done==true?"已完成":done==false?"未完成":"待同步"});row.Tag=i;rows.Items.Add(row);if(i==selected)row.Selected=true;}rows.EndUpdate();
 }
}
static class Program{
 [STAThread]static void Main(){Windows.SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);using(var guard=new Mutex(true,"Local\\WitnessIslandGuide11370412",out single)){if(!single){MessageBox.Show("助手已经在运行。");return;}Application.Run(new Guide());}}
 static bool single;
}
}
