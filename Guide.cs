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
    readonly Label message=new Label(); readonly Button listButton=new Button();
    readonly Label movementMessage=new Label();
    const int ReturnToStartShortcut=5, ToggleHintsShortcut=6;
    static readonly int[] shortcutKeys={0x76,0x77,0x78,0x79,0x7a,0x79,0x75};
    readonly bool[] keys=new bool[shortcutKeys.Length],registered=new bool[shortcutKeys.Length],pending=new bool[shortcutKeys.Length];
    bool shortcutsActive,hintsEnabled=true;
    string movementFeedback="";long movementUntil;
    Game game; IntPtr window; long manager; long lastAttach,lastSync;int mode,generation;
    Item target,pinned; int variant,lastInteraction=-1;PanelGraph graph; int[] path;string notice="",answerLabel="";long until;bool tracking,automatic,activeHint; long nextScan;
    sealed class Answer{public PanelGraph graph;public int[][] paths;public string message;}
    int[][] runtimeAlternatives;
    static readonly int[][] choiceRows={new[]{0xc80,0xca1,0xcb9},new[]{0xc22,0xc59,0xc68}};
    CancellationTokenSource cancel;Task<Answer> search;ListForm list;Item answerBoard,filmAnswer;PanelGraph answerGraph;
    readonly Item[] films;
    static long Now{get{return DateTime.UtcNow.Ticks/TimeSpan.TicksPerMillisecond;}}
    public Guide(){
        byId=all.ToDictionary(x=>x.id);
        films=all.Where(x=>x.kind=="film").ToArray();
        Text="见证者 · 岛屿解题助手";Size=new Size(510,275);MinimumSize=Size;StartPosition=FormStartPosition.CenterScreen;
        Font=new Font("Microsoft YaHei UI",10);hud.Font=Font;
        var title=new Label{Text="岛屿解题助手",Font=new Font(Font.FontFamily,17,FontStyle.Bold),AutoSize=true,Location=new Point(18,15)};
        message.SetBounds(20,57,455,35);message.Text="正在查找游戏窗口…";
        var how=new Label{Text="F6  题解开关     F7  路线     F8  模式     F9  清单",Location=new Point(20,98),AutoSize=true};
        movementMessage.SetBounds(20,128,455,35);
        UpdateMovementMessage();
        listButton.Text="查看收集清单";listButton.SetBounds(20,171,145,33);listButton.Click+=(s,e)=>OpenList();
        Controls.AddRange(new Control[]{title,message,how,movementMessage,listButton});
        clock.Tick+=(s,e)=>Tick();clock.Start();
        FormClosed+=(s,e)=>{clock.Stop();SetShortcuts(false);Reset();hud.Dispose();if(list!=null)list.Dispose();if(game!=null)game.Dispose();};
    }
    void Reset(){if(cancel!=null){cancel.Cancel();cancel.Dispose();cancel=null;}search=null;graph=null;answerGraph=null;answerBoard=null;filmAnswer=null;path=null;runtimeAlternatives=null;target=null;tracking=activeHint=false;notice="";answerLabel="";hud.Hide();}
    void Say(string msg){notice=msg;until=Now+2600;}
    void Detach(){SetShortcuts(false);Reset();if(game!=null)game.Dispose();game=null;window=IntPtr.Zero;status.Clear();manager=0;pinned=null;UpdateMovementMessage();}
    void SetShortcuts(bool active){
        if(shortcutsActive==active)return;
        shortcutsActive=active;
        for(int k=0;k<keys.Length;k++){
            if(active)registered[k]=Windows.RegisterHotKey(Handle,k+1,k==ReturnToStartShortcut?0x4002u:0x4000u,(uint)shortcutKeys[k]);
            else if(registered[k]){Windows.UnregisterHotKey(Handle,k+1);registered[k]=false;}
            pending[k]=false;keys[k]=false;
        }
    }
    protected override void WndProc(ref Message m){
        if(m.Msg==0x312){
            int k=m.WParam.ToInt32()-1;
            if(k>=0&&k<keys.Length&&shortcutsActive&&game!=null &&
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
            var press=new bool[keys.Length];
            bool ctrl=Windows.GetAsyncKeyState(0x11)<0;
            for(int k=0;k<keys.Length;k++){
                bool down=shortcutsActive&&!registered[k]&&(k==ReturnToStartShortcut?ctrl:k!=3||!ctrl)
                    && Windows.GetAsyncKeyState(shortcutKeys[k])<0;
                press[k]=pending[k]||down&&!keys[k];pending[k]=false;keys[k]=down;
            }
            if(press[2]&&(focused||onList)){if(onList)list.Close();else OpenList();return;}
            if(press[ToggleHintsShortcut]&&(focused||onList))ToggleHints();
            game.Refresh();
            if(manager!=game.Manager||generation!=game.Generation){
                game.StopMovement();UpdateMovementMessage();
                Reset();manager=game.Manager;generation=game.Generation;status.Clear();pinned=null;lastSync=0;
            }
            if(game.Landing){
                var landing=game.CheckLanding();
                if(landing==Game.LandingResult.Landed)ShowMovementFeedback("已落地 · 穿墙关闭");
                if(landing==Game.LandingResult.Recovered)ShowMovementFeedback("附近未能安全落地 · 已恢复飞行 · Ctrl+F10 可返回起点");
            }
            mode=game.Int(game.Base+0x62d5c4);
            if(lastSync==0 || Now-lastSync>2500 && (list!=null&&!list.IsDisposed&&list.Visible)){Sync();}
            message.Text=automatic?"自动提示 · F8 切换为指定目标":"指定目标 · F9 选题，F8 切换为自动提示";
            if(!focused || game.Float(game.Base+0x61e994)>.05 || mode==3){
                if(target!=null||hud.Visible)Reset();return;
            }
            var bounds=Windows.Client(window);if(bounds.Width<64||bounds.Height<64){Reset();return;}
            if(hud.Bounds!=bounds)hud.Bounds=bounds;
            if(press[3]||press[4]||press[ReturnToStartShortcut])ToggleMovement(press[3],press[4],press[ReturnToStartShortcut]);
            if(press[1]){
                automatic=!automatic;Reset();nextScan=0;
                if(!automatic&&pinned==null)Say("指定目标模式 · 按 F9 选择谜题");
            }
            if(!hintsEnabled){Draw(default(Camera),bounds.Size);return;}
            var camera=game.View();
            // An interaction change takes effect before the next proximity scan.
            int interaction=mode==2?-1:game.Active;
            if(interaction!=lastInteraction){lastInteraction=interaction;nextScan=0;}
            if(!activeHint && target!=null && (!NeedsHint(target)
                || answerBoard!=null&&!NeedsHint(answerBoard)
                || filmAnswer!=null&&!NeedsHint(filmAnswer))){
                Reset();nextScan=0;
            }
            if(Now>=nextScan){
                nextScan=Now+100;
                Select(camera,bounds.Size);
            }
            if(press[0]&&target!=null&&!tracking){
                variant++;
                if(runtimeAlternatives!=null)ShowRuntimeRoute();
                else SetPath();
            }
            if(search!=null&&search.IsCompleted){try{
                var answer=search.GetAwaiter().GetResult();
                if(!activeHint && answer.graph!=null && !NeedsHint(byId[answer.graph.id])){Reset();nextScan=0;return;}
                if(target.variable && answer.graph!=null&&!answer.graph.Same(PanelGraph.Read(game,answer.graph.id))){Reset();nextScan=0;return;}
                answerLabel=answer.message;
                if(answer.graph!=null && answer.graph.id!=target.id){answerBoard=byId[answer.graph.id];answerGraph=answer.graph;}
                runtimeAlternatives=answer.paths;
                if(runtimeAlternatives!=null)ShowRuntimeRoute();
            }catch(Exception e){answerLabel=e.Message;}search=null;}
            Draw(camera,bounds.Size);
        }catch(Exception e){
            if(e is OutOfMemoryException)throw;
            Reset();message.Text=e.Message;lastSync=0;
            if(status.Count>0){status=new Dictionary<int,bool?>();if(list!=null&&!list.IsDisposed)list.UpdateStatus(status);}
            if(game!=null && game.Process.HasExited)Detach();
        }
    }
    void ToggleHints(){
        hintsEnabled=!hintsEnabled;
        Reset();
        nextScan=0;
    }
    string ShortcutCaption(){
        return (automatic?"自动模式":"指定模式")+(hintsEnabled?" · 题解开启":" · 题解关闭")
            +"\nF6 题解开关　F7 切换路线　F8 切换模式　F9 收集清单"
            +"\nF10 穿墙 / 落地　Ctrl+F10 返回起点　F11 跑步加速";
    }
    void ToggleMovement(bool fly,bool run,bool returnToStart){
        try{
            if(returnToStart&&game.Flying){
                game.ReturnToFlightStart();
                ShowMovementFeedback("已返回穿墙起点");
            }else if(fly){
                if(!game.Flying&&mode!=2)throw new IOException("请先退出解谜视角，再开启穿墙飞行。");
                bool cancelling=game.Landing;
                game.SetFlying(!game.Flying,true);
                if(game.Landing)ShowMovementFeedback("正在尝试落地 · 请松开移动键 · F10 可取消");
                else ShowMovementFeedback(cancelling?"已取消落地，继续飞行":"穿墙飞行开启 · Ctrl+F10 返回起点");
            }
            if(run){
                game.SetFastRunning(!game.FastRunning);
                ShowMovementFeedback(game.FastRunning?"加速跑步 2 倍":"加速跑步关闭");
            }
        }catch(IOException e){ShowMovementFeedback(e.Message);}
    }
    void ShowMovementFeedback(string text){
        movementFeedback=text;
        movementUntil=Now+2200;
        UpdateMovementMessage();
    }
    void UpdateMovementMessage(){
        movementMessage.Text=(game!=null&&game.Landing?"F10  尝试落地中":game!=null&&game.Flying?"F10  穿墙飞行开启":"F10  穿墙飞行关闭")
            +"     "+(game!=null&&game.FastRunning?"F11  加速跑步 2 倍":"F11  加速跑步关闭");
    }
    bool NeedsHint(Item item){
        // The theater input is shared by all six films, each with its own completion flag.
        if(item.kind=="input")return films.Any(film=>game.Done(film)==false);
        if(item.kind=="obelisk"){
            bool? done;return !status.TryGetValue(item.id,out done)||done!=true;
        }
        return game.Done(item)==false;
    }
    static bool HasAlternatives(Item item){
        if(item.variable||item.kind!="panel")return false;
        return item.id==0x34d96 || (item.alternateControl&&item.alternativeRoutes!=null&&item.alternativeRoutes.Length>0)
            || (item.solutions!=null&&item.solutions.Length>1)
            || (item.routes!=null&&item.routes.Length>1)
            || (item.floorRoutes!=null&&item.floorRoutes.Length>1);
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
        Reset();list=new ListForm(all,status,item=>{pinned=item;nextScan=0;});
        list.FormClosed+=(s,e)=>{if(window!=IntPtr.Zero)Windows.SetForegroundWindow(window);};
        list.Show();list.Activate();
    }
    static double EdgeDistance(PointF p,PointF a,PointF b){
        double x=b.X-a.X,y=b.Y-a.Y,n=x*x+y*y;
        double t=n==0?0:Math.Max(0,Math.Min(1,((p.X-a.X)*x+(p.Y-a.Y)*y)/n));
        double dx=p.X-a.X-t*x,dy=p.Y-a.Y-t*y;return dx*dx+dy*dy;
    }
    Item Pick(Camera cam,Size size){
        PointF cursor=new PointF(game.Float(game.Gesture+0x18)*size.Width,size.Height-game.Float(game.Gesture+0x1c)*size.Width);
        if(mode==2)cursor=new PointF(size.Width*.5f,size.Height*.5f);
        double best=double.PositiveInfinity,depth=double.PositiveInfinity;Item hit=null;
        foreach(var ep in all.Where(x=>x.kind=="ep")){
            V start=V.At(ep.pos);double range=(start-cam.Eye).Length;PointF point;
            if(range>22||!cam.Project(start,size,out point)||point.X<0||point.Y<0||point.X>=size.Width||point.Y>=size.Height)continue;
            double distance=EdgeDistance(cursor,point,point);
            if((distance<best||distance==best&&range<depth) && NeedsHint(ep)){hit=ep;best=distance;depth=range;}
        }
        foreach(var i in all.Where(x=>x.surface!=null&&x.kind!="film")){
            if((V.At(i.pos)-cam.Eye).Length>22||!NeedsHint(i))continue;
            double score,dist;
            if(!ScreenDistance(i,cam,size,cursor,out score,out dist))continue;
            bool multi=HasAlternatives(i),bestMulti=hit!=null&&HasAlternatives(hit);
            if((multi&&!bestMulti) || multi==bestMulti&&(score<best||score==best&&dist<depth)){best=score;depth=dist;hit=i;}
        }
        return hit;
    }
    bool ScreenDistance(Item item,Camera cam,Size size,PointF cursor,out double best,out double depth){
        best=depth=double.PositiveInfinity;
        if(item.surface==null)return false;
        long ptr=game.Entity(item.owner);if(ptr==0)return false;
        Pose p=game.Transform(ptr);
        foreach(var tri in item.surface){
                PointF a,b,c;if(!cam.Project(p.Apply(V.At(tri,2)),size,out a)||!cam.Project(p.Apply(V.At(tri,7)),size,out b)||!cam.Project(p.Apply(V.At(tri,12)),size,out c))continue;
                double den=(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);if(Math.Abs(den)<.01)continue;
                double u=((cursor.X-a.X)*(c.Y-a.Y)-(cursor.Y-a.Y)*(c.X-a.X))/den;
                double v=((b.X-a.X)*(cursor.Y-a.Y)-(b.Y-a.Y)*(cursor.X-a.X))/den;
                if(Math.Max(a.X,Math.Max(b.X,c.X))<0||Math.Min(a.X,Math.Min(b.X,c.X))>=size.Width||
                   Math.Max(a.Y,Math.Max(b.Y,c.Y))<0||Math.Min(a.Y,Math.Min(b.Y,c.Y))>=size.Height)continue;
                double score=u>=0&&v>=0&&u+v<=1?0:Math.Min(EdgeDistance(cursor,a,b),Math.Min(EdgeDistance(cursor,b,c),EdgeDistance(cursor,c,a)));
            double dist=(p.Apply(V.At(tri,2))-cam.Eye).Length;if(score<best||score==best&&dist<depth){best=score;depth=dist;}
        }
        return !double.IsPositiveInfinity(best);
    }
    Item InteractionTarget(){
        if(mode==2||game.Active<0)return null;
        Item current;
        if(byId.TryGetValue(game.Active,out current))return current;
        if(pinned!=null&&pinned.kind=="ep"&&pinned.points.Contains(game.Active))return pinned;
        if(target!=null&&target.kind=="ep"&&target.points.Contains(game.Active))return target;
        return all.FirstOrDefault(x=>x.kind=="ep"&&x.points!=null&&x.points.Contains(game.Active));
    }
    void Select(Camera cam,Size size){
        Item i=InteractionTarget();
        bool interacting=i!=null;
        bool navigation=false;
        if(!interacting&&automatic)i=Pick(cam,size);
        else if(!interacting&&pinned!=null&&NeedsHint(pinned)){
            i=pinned.kind=="film"?byId[0x815]:pinned;
            navigation=i.kind!="panel"&&i.kind!="input";
        }
        if(i==null){
            if(target!=null)Reset();
            if(automatic)Say("自动提示 · 附近暂无可提示的谜题");
            return;
        }
        if(i==target&&interacting==activeHint){
            if(tracking==(navigation||i.kind=="ep")){
                if(tracking || graph!=null&&!i.variable&&i.id!=0x34d96)return;
                try{
                    var layout=PanelGraph.Read(game,i.id);
                    if(graph!=null&&graph.Same(layout)&&(answerBoard==null||answerGraph.Same(PanelGraph.Read(game,answerBoard.id))))return;
                }catch(IOException){if(graph==null)return;}
            }
        }
        int previousVariant=i==target?variant:0;
        Reset();
        target=i;tracking=navigation||i.kind=="ep";activeHint=interacting;variant=previousVariant;
        if(tracking)return;
        try{graph=PanelGraph.Read(game,i.id);}catch(IOException){graph=null;}
        SetPath();
    }
    bool Valid(int[] seq){
        if(graph==null||seq==null||seq.Length<2||seq.Any(i=>i<0||i>=graph.flags.Length))return false;
        var edges=new HashSet<long>();for(int i=0;i<graph.A.Length;i++)edges.Add(Edge(graph.A[i],graph.B[i]));
        return (graph.flags[seq[0]]&2)!=0 &&(graph.flags[seq.Last()]&1)!=0 && Enumerable.Range(1,seq.Length-1).All(i=>edges.Contains(Edge(seq[i-1],seq[i])));
    }
    static long Edge(int a,int b){return ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b);}
    void ShowRuntimeRoute(){
        variant%=runtimeAlternatives.Length;path=runtimeAlternatives[variant];
        answerLabel=answerBoard==null?"本轮实时解":"请画"+answerBoard.Title;
        if(runtimeAlternatives.Length>1)answerLabel+=String.Format(" · 路线 {0}/{1} · F7 切换",variant+1,runtimeAlternatives.Length);
        if(target.id==0xc09)answerLabel+=" · 记住地图上两个圆点的位置";
    }
    string ExitLabel(int node){
        float x=graph.xy[2*node],y=graph.xy[2*node+1];
        return (y>.66?"上":y<.34?"下":"")+(x>.66?"右":x<.34?"左":"中")+"出口";
    }
    void SetPath(){
        if(cancel!=null){cancel.Cancel();cancel.Dispose();cancel=null;}search=null;path=null;answerBoard=null;answerGraph=null;filmAnswer=null;
        if(target.name.EndsWith(" Timer")){answerLabel="完成唱片挑战后，游戏会一并计入三个计时器。";return;}
        if(target.floorRoutes!=null && target.floorRoutes.Length!=0){variant%=target.floorRoutes.Length;answerLabel="沿地板标线行走"+(target.floorRoutes.Length>1?" · F7 切换出口":"");return;}
        if(target.kind=="input"){
            var remaining=!automatic&&pinned!=null&&pinned.kind=="film"&&(activeHint||NeedsHint(pinned))
                ?new[]{pinned}:activeHint?films:films.Where(NeedsHint).ToArray();
            if(remaining.Length==0)return;
            variant%=remaining.Length;filmAnswer=remaining[variant];answerLabel="影片图案 · "+filmAnswer.Title;return;
        }
        if(target.id==0x34d96){
            if(graph==null){answerLabel="等待船只航线图加载。";return;}
            var ports=new PuzzleSearch(graph,CancellationToken.None).DestinationRoutes();
            if(ports.Length==0){answerLabel="当前船位暂无可航行的码头。";return;}
            variant%=ports.Length;path=ports[variant];
            answerLabel=String.Format("可达码头 {0}/{1} · F7 切换",variant+1,ports.Length);
            return;
        }
        var known=target.solutions??new int[0][];
        var additional=graph!=null&&graph.RouteSignature()==target.alternateGraph
            ?target.alternativeRoutes??new int[0][]:new int[0][];
        var valid=known.Concat(additional).Where(Valid).ToArray();
        if(valid.Length>0){variant%=valid.Length;path=valid[variant];answerLabel=valid.Length>1?String.Format("路线 {0}/{1} · F7 切换",variant+1,valid.Length):"完整路线";
            if(additional.Contains(path))answerLabel+=" · 规则推导";
            if(valid.Select(s=>s.Last()).Distinct().Count()>1){
                int end=path.Last();float y=graph.xy[2*end+1];
                answerLabel+=" · "+ExitLabel(end);
                if(target.id==0x17cc4)answerLabel+=y>.5?" · 电梯上行":" · 电梯下行";
                if(target.id==50035 && end==39)answerLabel+=" · 花坛环境谜题";
            }
            if(target.id==0x34c7f)answerLabel+=" · 船速 "+Enumerable.Range(0,graph.flags.Length).Count(n=>(graph.flags[n]&1)!=0&&graph.xy[2*n+1]<graph.xy[2*path.Last()+1]);
            if(target.id==0x181f5){
                int a=path[0]*2,b=path[1]*2;
                double angle=(graph.xy[a]-.5)*(graph.xy[b+1]-graph.xy[a+1])-(graph.xy[a+1]-.5)*(graph.xy[b]-graph.xy[a]);
                answerLabel+=angle>0?" · 逆时针":" · 顺时针";
            }
            return;
        }
        if(target.routes!=null&&target.routes.Length>0&&target.area!="终局挑战"){
            variant%=target.routes.Length;
            answerLabel=target.routes.Length>1?String.Format("原版路线 {0}/{1} · F7 切换",variant+1,target.routes.Length):"原版记录路线";
            return;
        }
        if(graph==null){answerLabel="此面板尚无可读取的画线题面。";return;}
        if(target.area!="终局挑战" && (graph.style&0x20000000)!=0 && graph.seq.Length==0){answerLabel="此题需要特定场景解法，暂无已核对路线。";return;}
        var boards=new List<PanelGraph>{graph};
        var choice=choiceRows.FirstOrDefault(row=>row.Contains(target.id));
        if(automatic&&!activeHint&&choice!=null)foreach(var id in choice.Where(i=>i!=target.id&&NeedsHint(byId[i])))try{boards.Add(PanelGraph.Read(game,id));}catch(IOException){}
        cancel=new CancellationTokenSource();var token=cancel.Token;
        answerLabel=choice==null?"正在计算当前题面…":"正在核对本排选板…";
        search=Task.Run(()=>{
            bool timedOut=false;
            foreach(var board in boards){
                token.ThrowIfCancellationRequested();
                try{
                    var solution=new PuzzleSearch(board,token).Solve();
                    if(solution!=null){
                        var paths=new[]{solution};
                        if(board.seq.Length==0)paths=paths.Concat(new PuzzleSearch(board,token).FindRoutes(3,250,paths,false)).ToArray();
                        return new Answer{graph=board,paths=paths};
                    }
                }
                catch(TimeoutException){timedOut=true;}
            }
            return new Answer{message=timedOut?"本轮求解超时，可按 F8 关闭后重试。":"当前题面没有找到满足规则的路线。"};
        },token);
    }
    void Draw(Camera cam,Size size){
        hud.Lines.Clear();hud.Marker=null;hud.Caption="";
        if(!hintsEnabled||target==null){if(hintsEnabled&&Now<until)hud.Caption=notice;}
        else if(tracking){
            DrawNavigation(cam,size);
            if(target.floorRoutes!=null && target.floorRoutes.Length>0)Floor(cam,size,target.floorRoutes[variant%target.floorRoutes.Length]);
            if(target.kind=="ep"){
                hud.Caption+="\n"+target.tip;
                PointF start;bool seesStart=cam.Project(V.At(target.pos),size,out start)&&start.X>=0&&start.X<size.Width&&start.Y>=0&&start.Y<size.Height;
                if(target.recorded && (activeHint||IsPinnedTarget()||seesStart && (V.At(target.pos)-cam.Eye).Length<65)){
                    if(target.plateRoute)Floor(cam,size,target.pointPos);
                    else{V? prev=null;for(int j=0;j<target.points.Length;j++){long e=game.Entity(target.points[j]);if(e==0){prev=null;continue;}V v=game.Transform(e).Pos;if(prev.HasValue)Line(cam,size,prev.Value,v,j==1,false);prev=v;}}
                    if(!activeHint&&hud.Lines.Count>0)hud.Caption+=" · 路线预览，移动视角对齐景物";
                }
            }
        }else{
            hud.Caption=target.area+" · "+target.Title+"   "+answerLabel;
            var board=answerBoard??target;var drawingGraph=answerGraph??graph;
            long e=game.Entity(board.owner);Pose pose=e!=0?game.Transform(e):new Pose();
            if(target.floorRoutes!=null && target.floorRoutes.Length>0)Floor(cam,size,target.floorRoutes[variant]);
            else if(target.kind=="input"){if(filmAnswer!=null&&filmAnswer.code!=null)DrawUV(cam,size,pose,board,graph,filmAnswer.code,false);}
            else if(path!=null && board.surface!=null){
                DrawUV(cam,size,pose,board,drawingGraph,path.Select(i=>new[]{drawingGraph.xy[i*2],drawingGraph.xy[i*2+1]}).ToArray(),false);
                if(drawingGraph.sym.Length==drawingGraph.flags.Length && path.All(i=>drawingGraph.sym[i]>=0&&drawingGraph.sym[i]<drawingGraph.flags.Length))
                    DrawUV(cam,size,pose,board,drawingGraph,path.Select(i=>drawingGraph.sym[i]).Select(i=>new[]{drawingGraph.xy[i*2],drawingGraph.xy[i*2+1]}).ToArray(),true);
            }
        else if(target.routes!=null&&target.routes.Length>0 && !target.variable){
                int recorded=path==null||target.nodes==null?-1:Array.FindIndex(target.nodes,
                    route=>route.Length>0&&route.Select(edge=>edge[0]).Concat(new[]{route.Last()[1]}).SequenceEqual(path));
                var row=target.routes[recorded>=0?recorded:variant%target.routes.Length];var own=game.Transform(game.Entity(target.id));
                for(int j=0;j<row.Length;j++)Line(cam,size,own.Apply(V.At(row[j])),own.Apply(V.At(row[j],3)),j==0,false);
            }
            if(!activeHint&&IsPinnedTarget()&&hud.Lines.Count==0){
                DrawNavigation(cam,size);
                if(!String.IsNullOrEmpty(answerLabel))hud.Caption+="\n"+answerLabel;
            }
        }
        if(Now<movementUntil)hud.Caption+=String.IsNullOrEmpty(hud.Caption)?movementFeedback:"\n"+movementFeedback;
        hud.Caption=ShortcutCaption()+(String.IsNullOrEmpty(hud.Caption)?"":"\n"+hud.Caption);
        if(!hud.Visible)hud.Show();hud.Invalidate();
    }
    bool IsPinnedTarget(){
        return !automatic&&pinned!=null&&target!=null&&(target==pinned||target.kind=="input"&&pinned.kind=="film");
    }
    void DrawNavigation(Camera cam,Size size){
        bool standing=target.view!=null&&(V.At(target.view)-cam.Eye).Length<3;
        V loc=V.At(standing?target.pos:target.view??target.pos);
        PointF point;
        if(cam.Project(loc,size,out point)&&point.X>=0&&point.Y>=0&&point.X<size.Width&&point.Y<size.Height){
            hud.Marker=point;
            hud.MarkerText=target.view!=null&&!standing?"观察区":target.kind=="ep"?"图案起点":target.kind=="input"?"放映厅输入板":"目标";
        }
        var delta=loc-cam.Eye;
        var forward=cam.Corner+cam.H*.5+cam.Vt*.5-cam.Eye;
        double yaw=Math.Atan2(delta.Dot(cam.H)/cam.H.Length,delta.Dot(forward)/forward.Length)*180/Math.PI;
        string bearing=(Math.Abs(yaw)<8?"正前方":(yaw<0?"向左转 ":"向右转 ")+Math.Abs(yaw).ToString("0")+"°")+" · 高差 "+delta.Z.ToString("+0.0;-0.0;0")+" 米";
        var label=target.kind=="input"&&IsPinnedTarget()?pinned:target;
        hud.Caption=label.area+" · "+label.Title+"   "+delta.Length.ToString("0.0")+" 米   "+bearing;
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
        PointF p,q;bool startsOnScreen;
        if(cam.ProjectSegment(a,b,size,out p,out q,out startsOnScreen))
            hud.Lines.Add(new Stroke{A=p,B=q,first=first&&startsOnScreen,secondary=secondary,arrow=true});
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
    var go=new Button{Text="设为指定目标",Dock=DockStyle.Bottom,Height=40};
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
