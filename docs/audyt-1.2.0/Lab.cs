using FixSpark.Core;
using FixSpark.Tests;
using System.IO.Compression;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using System.Reflection;
using System.Globalization;
using System.Runtime.CompilerServices;

internal static partial class Lab {
 static readonly ProgramProfile A=Desk.Program(), B=Desk.Program("p2","Beta") with {IssuesRepository="ktos/pliki"};
 static readonly ProgramProfile Split=A with {SeparateFiles=true,FilesRepository="ktos/pliki",FilesToken=Sample.Token};
 static void Print(string msg)=>Console.WriteLine(msg);
 static int Post(FakeGitHub g)=>g.Requests.Count(r=>r.Method=="POST" && r.Path.EndsWith("/issues"));
 static int Put(FakeGitHub g)=>g.Sent("PUT","/contents/").Count();
 static bool NewIssue(Request r)=>r.Method=="POST" && r.Path.EndsWith("/issues");
 static void Tick(Desk d,int seconds=301)=>d.GitHub.Now=d.Time.Now=d.Time.Now.AddSeconds(seconds);
 static string State(string dir,FakeGitHub g, ReportQueue q) {
  var item=q.Waiting().FirstOrDefault();
  var flags=item==null?"-":$"{item.Sent.Count}/{(item.Uncertain==null?0:1)}/{(item.NeedsConsent?1:0)}/{(item.IsRestored?1:0)}";
  int Count(string part,string name="*")=>Directory.Exists(Path.Combine(dir,part))?Directory.GetFiles(Path.Combine(dir,part),name,SearchOption.AllDirectories).Length:0;
  return $"D{Count("szkic","szkic.json")} Q{Count("kolejka","zgloszenie.json")}+{Count("kolejka")-Count("kolejka","zgloszenie.json")} C{Count("zgloszenia","*.json")} {flags} HTTP={g.Requests.Count} PUT={Put(g)}/{g.Files.Count} POST={Post(g)}/{g.Issues.Count}";
 }
 static void Snap(Desk d,string tag)=>Print($"{tag} {State(d.Folder.Path,d.GitHub,d.Queue)}");
 static void Copy(string a,string b) {
  Directory.CreateDirectory(b);
  foreach(var x in Directory.GetFiles(a)) File.Copy(x,Path.Combine(b,Path.GetFileName(x)));
  foreach(var x in Directory.GetDirectories(a)) Copy(x,Path.Combine(b,Path.GetFileName(x)));
 }
 static async Task Cuts(){
  foreach(bool split in new[]{false,true}) for(int i=1;i<=30;i++) {
   bool reached=false;
   foreach(bool after in new[]{false,true}){
    using var d=new Desk(split?Split:A);var g=d.GitHub;var q=d.Queue;var dest=d.Folder.File("restart");
    string id=split?"CUT-S":"CUT-A";var r=Sample.Report(id) with {Log="log"};
    AttachmentSource[] files=[Sample.File("a.png","A",true),Sample.File("b.txt","B")];
    q.SaveDraft(r,files);await q.AddAsync(r,files,default,A.IssuesRepository);
    bool cut=false;string point="",label="";
    void Stop(Request req){cut=reached=true;label=req.Method+" "+req.Path.Split('/').Last();point=State(d.Folder.Path,g,q);Copy(Path.Combine(d.Folder.Path,"kolejka"),Path.Combine(dest,"kolejka"));Copy(Path.Combine(d.Folder.Path,"szkic"),Path.Combine(dest,"szkic"));throw new HttpRequestException("cut");}
    g.Before=x=>{if(g.Requests.Count==i&&!after)Stop(x);return null;};
    g.After=x=>{if(g.Requests.Count==i&&after)Stop(x);};
    await d.Sender.SendAsync(id,default);
    if(!cut)break;
    g.After=null;g.Before=null;Tick(d);
    var next=new ReportQueue(dest);bool hidden=next.LoadDraft()==null;
    var sender=new ReportSender(d.Http,next,()=>d.Settings.Current,d.Time);
    var res=await sender.SendAsync(id,default);
    if(res.UncertainAttempt is {} uncertain && g.Issues.Count==0 && next.AllowResend(id,uncertain)) res=await sender.SendAsync(id,default);
    Print($"{id} {i}{(after?"+":"-")} {label} {point} => {State(dest,g,next)} OK={hidden&&res.Number==1&&g.Issues.Count==1&&g.Files.Count==3}");
   }
   if(!reached)break;
  }
 }
 static async Task QueueCases(){
  foreach(int seconds in new[]{59,61,301}){
   using var d=new Desk(A);var g=d.GitHub;string id="L"+seconds;var r=Sample.Report(id);
   d.Queue.SaveDraft(r,[]);Snap(d,id+" draft");await d.Queue.AddAsync(r,[],default,"ktos/repo");d.Queue.ClearDraft();
   g.After=x=>{if(NewIssue(x))throw new HttpRequestException("lost");};
   await d.Sender.SendAsync(id,default);Snap(d,id+" lost");g.After=null;Tick(d,seconds);
   g.HideIssues=true;var next=new ReportQueue(d.Folder.Path);
   var s=new ReportSender(d.Http,next,()=>d.Settings.Current,d.Time);
   await s.SendWaitingAsync(default);Snap(d,id+" hidden");g.HideIssues=false;Tick(d);await s.SendWaitingAsync(default);Snap(d,id+" visible");
  }
  foreach(int code in new[]{403,429,500,422}){
   using var d=new Desk(A);var g=d.GitHub;string id="H"+code;await d.Queue.AddAsync(Sample.Report(id),[],default);
   g.Before=x=>NewIssue(x)&&(code!=422||x.Json["labels"]!=null)?FakeGitHub.Reply(code,"fake",("Retry-After",code==429?"30":"")):null;
   var result=await d.Sender.SendAsync(id,default);Snap(d,id+" response");
   if(code==422)Print($"H422 created={result.Number!=null} warning={result.Error!=null} finalLabels={g.Requests.Last().Json["labels"]!=null}");
   g.Before=null;if(code==429){Tick(d,29);await d.Sender.SendAsync(id,default);Snap(d,id+" +29s");}
   Tick(d);await d.Sender.SendWaitingAsync(default);Snap(d,id+" retry");
  }
  foreach(bool post in new[]{false,true}){
   using var d=new Desk(Split);var g=d.GitHub;var id=post?"LOCK-POST":"LOCK-PUT";FileStream? held=null;
   await d.Queue.AddAsync(Sample.Report(id),[Sample.File("a.txt","A")],default);
   g.After=x=>{if(post?NewIssue(x):x.Method=="PUT")held=File.Open(d.Folder.File($"kolejka/{id}/zgloszenie.json"),FileMode.Open,FileAccess.Read,FileShare.Read);};
   var result=await d.Sender.SendAsync(id,default);held?.Dispose();g.After=null;
   Snap(d,id+" lock success="+(result.Number!=null));Tick(d);d.Restart();await d.Sender.SendWaitingAsync(default);Snap(d,id+" restart");
  }
  {
   using var d=new Desk(Split);var g=d.GitHub;const string id="OFF";
   await d.Queue.AddAsync(Sample.Report(id),[Sample.File("a.txt","A"),Sample.File("b.txt","B")],default);
   g.Before=_=>throw new HttpRequestException("offline");await d.Sender.SendAsync(id,default);Snap(d,"OFF offline");
   g.Before=x=>x.Path.EndsWith("b.txt")?throw new HttpRequestException("offline"):null;await d.Sender.SendAsync(id,default);Snap(d,"OFF partial");
   g.Before=null;d.Restart();using var cts=new CancellationTokenSource();
   using var gate=new ManualResetEventSlim();var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
   g.Before=x=>{if(x.Method=="PUT"){started.TrySetResult();gate.Wait(5000);}return null;};
   var bg=d.Sender.KeepSendingAsync(_=>{},cts.Token);
   await started.Task.WaitAsync(TimeSpan.FromSeconds(10));var manual=d.Sender.SendAsync(id,default);bool delayed=!manual.IsCompleted;gate.Set();var done=await manual;cts.Cancel();await bg;
   Snap(d,$"OFF concurrent delayed={delayed} result={done.Number}");
  }
  {
   using var d=new Desk(A);var g=d.GitHub;const string id="BAK";await d.Queue.AddAsync(Sample.Report(id),[],default,"ktos/repo");
   var zip=d.Backups.Make(BackupReason.Daily);await d.Sender.SendAsync(id,default);Snap(d,id+" sent");
   await d.Backups.RestoreAsync(zip,new(false,true));Snap(d,id+" restore");d.Restart();
   var res=await d.Sender.SendAsync(id,default);Snap(d,id+" found="+res.Number);
  }
  {
   using var d=new Desk(A);const string id="BAK-OLD";await d.Queue.AddAsync(Sample.Report(id),[],default,"ktos/repo");
   var zip=d.Backups.Make(BackupReason.Daily);await d.Sending.SendAsync(Sample.Report(id));await d.Backups.RestoreAsync(zip,new(false,true));await d.Sending.SendRestoredAsync();
   Snap(d,"BAK-OLD same session done="+d.Sending.Items.Single().IsDone);
   await d.Sender.SendWaitingAsync(default);Snap(d,"BAK-OLD tick");
  }
 }

 static async Task Scope(){
  using var thread=new UiThread(); await thread;
  {
   using var d=new Desk(A);var g=d.GitHub;var r=await d.TypedAsync();r.Title="ROUTE";await r.PreviewCommand.ExecuteAsync(null);
   g.Before=_=>throw new HttpRequestException("offline");await r.SendCommand.ExecuteAsync(null);await r.LastSend;await r.Checking;await r.DraftSaving;
   var q=d.Queue.Waiting().Single();var editor=d.NewSettings();editor.Selected!.IssuesRepository="ktos/pliki";
   await editor.SaveCommand.ExecuteAsync(null);await r.Checking;g.Before=null;Tick(d);
   var sent=await d.Sender.SendWaitingAsync(default);
   Print($"ROUTE pre={d.Dialogs.Preview?.Target} saved={q.Repository} post={g.Requests.LastOrDefault(NewIssue)?.Path} prompts={d.Dialogs.Questions.Count} n={sent.Count}");Snap(d,"ROUTE");
  }
  {
   using var d=new Desk(Split);var g=d.GitHub;const string id="VISIBLE";await d.Queue.AddAsync(Sample.Report(id),[Sample.File("a.txt","A")],default);
   g.Repositories["ktos/pliki"]["private"]=false;var res=await d.Sender.SendAsync(id,default);Snap(d,"VISIBLE asks="+res.Public);
   d.Queue.AllowPublic(id,res.Public);g.Repositories["ktos/repo"]["private"]=false;res=await d.Sender.SendAsync(id,default);Snap(d,"VISIBLE asks="+res.Public);
   d.Queue.AllowPublic(id,res.Public);await d.Sender.SendAsync(id,default);Snap(d,"VISIBLE granted");
  }
  {
   using var d=new Desk(Split);var g=d.GitHub;const string id="TURN";
   await d.Queue.AddAsync(Sample.Report(id),[Sample.File("a.txt","A"),Sample.File("b.txt","B")],default);
   g.After=x=>{if(x.Method=="PUT")g.Repositories["ktos/pliki"]["private"]=false;};
   int writes=0;g.Before=x=>{if(x.Method=="PUT"&&!(bool)g.Repositories["ktos/pliki"]["private"]!)writes++;return null;};
   var result=await d.Sender.SendAsync(id,default);
   Snap(d,$"TURN publicPUT={writes} asks={result.NeedsConsent}");
  }
  {
   using var d=new Desk(A);var g=d.GitHub;await d.Queue.AddAsync(Sample.Report("TYPE"),[],default);
   g.After=x=>{if(x.Path.EndsWith("/issue-types"))g.Repositories["ktos/repo"]["private"]=false;};
   var res=await d.Sender.SendAsync("TYPE",default);
   Snap(d,$"TYPE computerInBody={g.Issues.Any(j=>j["body"]!.ToString().Contains("KOMPUTER"))} asks={res.NeedsConsent}");
  }
  {
   using var d=new Desk(Split);var g=d.GitHub;g.Repositories["ktos/pliki"]["private"]=false;
   var r=await d.TypedAsync();r.Title="LONG";r.Description=new string('x',28001)+" END-LONG";
   await r.PreviewCommand.ExecuteAsync(null);d.Dialogs.Answers.Enqueue("Wyślij publicznie");
   await r.SendCommand.ExecuteAsync(null);await r.LastSend;await r.Checking;await r.DraftSaving;
   Print("LONG consent="+string.Join(" | ",d.Dialogs.Questions).Replace("\n"," ").Replace("\r"," ")+$" previewTXT={d.Dialogs.Preview?.Texts.Count} publicFull={g.Files.Values.Any(x=>x.EndsWith("END-LONG"))}");
  }
  {
   using var d=new Desk(Split);var g=d.GitHub;
   var r=await d.TypedAsync();r.Title="REDACT";r.Description=Sample.Token;r.Area=Sample.Token;
   d.Clipboard.Content=[Sample.File(Sample.Token+".txt","test")];await r.PasteCommand.ExecuteAsync(null);
   await r.PreviewCommand.ExecuteAsync(null);await r.DraftSaving;
   Print($"REDACT draftRaw={File.ReadAllText(d.Folder.File("szkic/szkic.json")).Contains(Sample.Token)} previewBody={d.Dialogs.Preview!.Body.Contains(Sample.Token)} previewName={d.Dialogs.Preview.Attachments.Single().Contains(Sample.Token)}");
   await r.SendCommand.ExecuteAsync(null);await r.LastSend;await r.Checking;await r.DraftSaving;
   Print($"REDACT blocked={!g.Requests.Any(NewIssue)}");
   r.Area="API";await r.SendCommand.ExecuteAsync(null);await r.LastSend;await r.Checking;await r.DraftSaving;
   var post=g.Requests.Single(NewIssue).Json;Print($"REDACT inPutPath={g.Requests.Any(x=>x.Method=="PUT"&&x.Path.Contains(Sample.Token))} inBodyUrl={post["body"]!.ToString().Contains(Sample.Token)} inLabels={post["labels"]!.ToString().Contains(Sample.Token)}");
  }
  {
   using var d=new Desk(Split);var g=d.GitHub;const string id="BYTES";
   await d.Queue.AddAsync(Sample.Report(id),[Sample.File("a.txt","NEW")],default);
   g.After=x=>{if(x.Method=="PUT")throw new HttpRequestException("lost");};await d.Sender.SendAsync(id,default);
   g.After=null;g.Files[g.Files.Keys.Single()]="OTHER";Tick(d);d.Restart();var res=await d.Sender.SendAsync(id,default);Snap(d,$"BYTES success={res.Number!=null} linkedOther={g.Issues.Count>0 && g.Files.Values.Single()=="OTHER"}");
  }
 }
 static async Task Flow(){
  using var d=new Desk(A,B);await d.Ui;var g=d.GitHub;
  var config=new AppSettings(new ConfigStore(d.Folder.Path,new FakeSecretBox()));
  foreach(var p in config.Current.Programs) {var check=await new GitHubClient(d.Http,d.Time).CheckAsync(p,default);Print($"CFG {p.Id} {p.IssuesRepository} missing={check.Missing.Count}");}
  foreach(var kind in new[]{ReportKind.Bug,ReportKind.Idea}){
   var r=d.Report;await r.StartAsync();await r.Checking;
   var path=d.Folder.File("input.json");File.WriteAllText(path,"{\"title\":\"TEST\",\"context\":\"ctx\",\"programVersion\":\"7\"}");
   var data=new StartArguments("Beta",path).Read(d.Folder.Path);await r.ReceiveAsync(data);data.DeleteFile();
   r.Kind=kind;r.Description="Opis testowy";await r.Checking;
   var file=d.Folder.File("a.txt");File.WriteAllText(file,"ABC");await r.AddFilesAsync([file]);File.WriteAllText(file,"xyz");
   var img=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
   d.Clipboard.Content=[new AttachmentSource("",true,()=>new MemoryStream(img))];await r.PasteCommand.ExecuteAsync(null);
   await r.PreviewCommand.ExecuteAsync(null);var preview=d.Dialogs.Preview!;int before=g.Requests.Count;
   d.Dialogs.SavePath=d.Folder.File(kind+".zip");await r.SaveToFileCommand.ExecuteAsync(null);
   using(var zip=ZipFile.OpenRead(d.Dialogs.SavePath)){
    Print($"FLOW {kind} target={preview.Target} prev={string.Join("|",preview.Attachments)} ZIP={string.Join("|",zip.Entries.Where(x=>x.FullName.StartsWith("pliki/")).Select(x=>x.Name+":"+x.Length))} HTTPexport={g.Requests.Count-before}");
   }
   await r.CloseAsync();await r.DraftSaving;Snap(d,"FLOW draft");d.Restart();r=d.Report;await r.StartAsync();await r.Checking;
   await r.PreviewCommand.ExecuteAsync(null);
   Print($"FLOW reloaded={r.Kind} target={r.Program?.Id} ctx={r.Context=="ctx"} version={d.Dialogs.Preview!.Body.Contains("Beta 7")} bytes={string.Join(",",r.Attachments.Select(x=>x.Size))} text={r.Description=="Opis testowy"}");
   await r.SendCommand.ExecuteAsync(null);await r.LastSend;await r.Checking;await r.DraftSaving;
   var put=g.Requests.Where(x=>x.Method=="PUT").TakeLast(2).Select(x=>Convert.FromBase64String(x.Json["content"]!.ToString())).ToArray();
   var post=g.Requests.Last(NewIssue);Print($"FLOW body={post.Json["body"]!.ToString().Contains("Opis testowy")} kind={post.Json["labels"]!.ToString().Contains(kind==ReportKind.Bug?"bug":"enhancement")} sent={post.Path} bytesOK={put.Length==2&&Encoding.UTF8.GetString(put[0])=="ABC"&&put[1].SequenceEqual(img)}");
   Snap(d,"FLOW sent");d.Restart();
  }
 }
 static async Task ListCases(){
  using var d=new Desk(A,B);await d.Ui;var g=d.GitHub;
  var body=ReportText.Body(Sample.Report("EDIT"),[new SentAttachment("a.txt","https://example.com/a.txt",false)]);
  var a=g.Add("match A",body);var b=g.Add("match B",repository:"ktos/pliki");var c=g.Add("other");
  foreach(var (j,p) in new[]{(a,A),(b,B)}){j["number"]=7;j["html_url"]=$"https://github.com/{p.IssuesRepository}/issues/7";}
  var l=d.NewList();await l.StartAsync();l.Search="match";l.Select(l.Rows);
  var cmd=(IAsyncRelayCommand)l.StatusMenu.Choices.Single(x=>x.Name=="W trakcie").Command;
  d.Dialogs.Answers.Enqueue("Nie zmieniaj");await cmd.ExecuteAsync(null);Print("BULK cancel writes="+g.Writes.Count());
  d.Dialogs.Answers.Enqueue("Zmień 2 zgłoszenia");await cmd.ExecuteAsync(null);
  l.ClearFiltersCommand.Execute(null);await l.RefreshCommand.ExecuteAsync(null);await l.CacheSaving;
  Print($"BULK server={string.Join("|",g.Issues.Select(j=>string.Join(",",FakeGitHub.LabelsOf(j))))} list={string.Join("|",l.Rows.Select(x=>x.Title+":"+x.Status))} writes={string.Join("|",g.Writes.Select(x=>x.Path))}");Snap(d,"BULK refresh");
  l.Select([l.Rows.Single(x=>x.Title=="match A")]);await l.EditCommand.ExecuteAsync(null);
  var ed=d.Dialogs.Edit!;ed.Description="V2";a["body"]=body.Replace("Kwota jest zła.","V1");g.Comments["ktos/repo#7"]=[FakeGitHub.Comment("third","user",g.Now)];a["comments"]=1;
  d.Dialogs.Answers.Enqueue("Wróć do edycji");await ed.SaveCommand.ExecuteAsync(null);
  Print($"EDIT decline={a["body"]!.ToString().StartsWith("V1")} patches={g.Sent("PATCH","issues").Count()}");
  d.Dialogs.Answers.Enqueue("Zapisz moją wersję");await ed.SaveCommand.ExecuteAsync(null);
  Print($"EDIT accept={a["body"]!.ToString().StartsWith("V2")} rest={a["body"]!.ToString().Contains("a.txt")} comments={g.Comments["ktos/repo#7"].Count}");
  l.ReplyCommand.Execute(null);l.Details!.ReplyText="Reply";await l.Details.SendReplyCommand.ExecuteAsync(null);
  Print($"EDIT reply comments={g.Comments["ktos/repo#7"].Count}");
  await l.EditCommand.ExecuteAsync(null);ed=d.Dialogs.Edit!;ed.Description="V4";
  g.Before=x=>{if(x.Method=="GET"&&x.Path=="/repos/ktos/repo")a["body"]=a["body"]!.ToString().Replace("V2","V3").Replace("a.txt","third.txt");return null;};
  int asks=d.Dialogs.Questions.Count;await ed.SaveCommand.ExecuteAsync(null);g.Before=null;
  Print($"EDIT race mine={a["body"]!.ToString().StartsWith("V4")} newFile={a["body"]!.ToString().Contains("third.txt")} prompts={d.Dialogs.Questions.Count-asks} comments={g.Comments["ktos/repo#7"].Count}");
  await l.PromptCommand.ExecuteAsync(null);var ai=d.Dialogs.Prompt!;ai.Model="GPT";ai.SaveModel=false;int old=g.Writes.Count();await ai.OpenChatCommand.ExecuteAsync(null);
  Print($"AI GPT copied={ai.Preview==d.Clipboard.Text} containsTitle={d.Clipboard.Text?.Contains("match A")} writes={g.Writes.Count()-old} opened={string.Join(",",d.Dialogs.Opened)}");
  ai.SaveModel=true;await ai.CopyCommand.ExecuteAsync(null);Print($"AI persist={string.Join(",",FakeGitHub.LabelsOf(a))} opened={d.Dialogs.Opened.Count}");
  await l.CloseAsync();g.Before=_=>throw new HttpRequestException("offline");var offline=d.NewList();await offline.StartAsync();Print($"BULK offline rows={offline.Rows.Count} errors={offline.Problems.Count}");await offline.CloseAsync();
 }

 static double Heap(){
  GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();return GC.GetTotalMemory(true)/1048576d;
 }
 static async Task Prompt(){
  using var d=new Desk(A);await d.Ui;
  var text=string.Concat(Enumerable.Repeat("Zwykły opis błędu w programie, z linkiem https://example.com/a i kwotą 12,30.\n",40));
  var issues=Enumerable.Range(1,200).Select(number=>(new IssueItem(
    "p1","ktos/repo",number,"Tytuł",text,"Błąd",null,null,null,IssueStatus.New,"jan",d.Time.Now,d.Time.Now,1,
    $"https://github.com/ktos/repo/issues/{number}",[]),(IReadOnlyList<string>)[text])).ToList();
  var vm=new AiPromptViewModel(d.Settings,AiPrompt.Prepare(d.Settings.Current.Programs[0],issues),d.Clipboard,d.Dialogs);
  await vm.Building;vm.SaveModel=false;
  var latency=new List<double>();int ok=0;
  for(int n=0;n<100;n++){
   var sw=Stopwatch.StartNew();
   vm.Extra="FIRST"+n;vm.Extra="SECOND"+n;vm.Extra="FINAL"+n;vm.Skills[0].IsChecked=!vm.Skills[0].IsChecked;
   latency.Add(sw.Elapsed.TotalMilliseconds);
   await vm.CopyCommand.ExecuteAsync(null);
   if(d.Clipboard.Text==vm.Preview&&vm.Preview.Contains("FINAL"+n))ok++;
  }
  Print($"AI valid={ok}/100 p95={latency.Order().ElementAt(94):F2}ms chars={vm.Preview.Length}");
 }
 static async Task Bench(){
  using var d=new Desk(A);await d.Ui;var g=d.GitHub;
  d.Report.Dispose(); for(int i=1;i<=3000;i++)g.Add((i%3==0?"target ":"other ")+i,new string('d',300),[i%2==0?"blue":"red"]);
  Tick(d,3600);var l=d.NewList();
  await l.StartAsync();await l.CacheSaving;int http=0;var original=l.Rows.ToHashSet(); var oldData=new List<WeakReference>();
  for(int round=0;round<=60;round++){
   var sw=Stopwatch.StartNew();
   if(round>0){if(round%5==0)oldData.AddRange(l.Rows.Take(100).Select(x=>new WeakReference(x.Data)));Tick(d,300);await l.RefreshAsync(whole:round%5==0);await l.CacheSaving;}
   sw.Stop();
   if(round%5==0){
    var t=new List<double>();
    for(int k=0;k<23;k++){
     var timer=Stopwatch.StartNew();l.Search="target";if(l.Rows.Count!=1000)throw new Exception("filter");l.Search="";timer.Stop();
     if(k>=2)t.Add(timer.Elapsed.TotalMilliseconds);
    }
    await l.FilterSaving;await l.CacheSaving;t.Sort();
    double heap=Heap();using var process=Process.GetCurrentProcess();
    Print($"PERF n={round} rows={l.Rows.Count} reused={l.Rows.Count(original.Contains)} GET+={g.Requests.Count-http} total={g.Requests.Count} pairedMs={t[10]:F2} p95={t[19]:F2} heapMiB={heap:F2} privateMiB={process.PrivateMemorySize64/1048576d:F2} oldLive={oldData.Count(x=>x.IsAlive)}/{oldData.Count} cache={new IssueCache(d.Folder.Path).Load("ktos/repo")!.Issues.Count}");
    http=g.Requests.Count;
   }
   if(round>0)Print($"REFRESH n={round} ms={sw.Elapsed.TotalMilliseconds:F1} req={g.Requests.Count}");
  }
  await l.CloseAsync();
 }
 [MethodImpl(MethodImplOptions.NoInlining)]
 static WeakReference Change(ReportQueue q,int n) {
  byte[] bytes=new byte[4*1024*1024];bytes[0]=(byte)n;
  var r=Sample.Report("DRAFT");q.SaveDraft(r,[new AttachmentSource($"a{n}.txt",false,()=>new MemoryStream(bytes))]);q.SaveDraft(r,[]);return new WeakReference(bytes);
 }
 static Task Memory(){
  using var d=new Desk(A);var q=d.Queue;var refs=new List<WeakReference>();
  for(int n=0;n<=12;n++){
   if(n>0)refs.Add(Change(q,n));
   if(n%4==0)Print($"DRAFT n={n} MiB={Heap():F2} live={refs.Count(x=>x.IsAlive)} onDisk={(n==0?0:Directory.GetFiles(d.Folder.File("szkic/pliki")).Length)}");
  }
  q.ClearDraft();Print($"DRAFT clear MiB={Heap():F2} live={refs.Count(x=>x.IsAlive)}");GC.KeepAlive(q);return Task.CompletedTask;
 }
 static async Task More(){
  using var ui=new UiThread();await ui;
  {
   using var d=new Desk(A);var g=d.GitHub;var r=await d.TypedAsync();r.Title="CONSENT";
   await r.PreviewCommand.ExecuteAsync(null);g.Repositories["ktos/repo"]["private"]=false;
   d.Dialogs.Answers.Enqueue("Nie wysyłaj");await r.SendCommand.ExecuteAsync(null);await r.LastSend;await r.Checking;await r.DraftSaving;Snap(d,$"CONSENT decline hasTitle={r.Title=="CONSENT"}");
  }
  {
   using var d=new Desk(A);var g=d.GitHub;var r=await d.TypedAsync();r.Title="RESTART";
   g.Before=_=>throw new HttpRequestException("offline");await r.SendCommand.ExecuteAsync(null);await r.LastSend;await r.Checking;await r.DraftSaving;
   g.Before=null;g.Repositories["ktos/repo"]["private"]=false;await d.Sending.RetryCommand.ExecuteAsync(d.Sending.Items.Single());Snap(d,"RESTART ask");
   d.Restart();g.Before=_=>throw new HttpRequestException("offline");
   using var stop=new CancellationTokenSource();var work=d.Sending.StartAsync(stop.Token);
   await Desk.UntilAsync(()=>d.Sending.Items.Count==1&&d.Sending.Items[0].Status.Contains("internet"));
   var item=d.Sending.Items[0];Print($"RESTART offline canAgree={item.CanAgree} canRetry={item.CanRetry} status={item.Status}");stop.Cancel();await work;
  }
  {
   using var d=new Desk(A);var g=d.GitHub;var r=await d.TypedAsync();r.Title="DRAFT";
   await r.DraftSaving;
   using(var guard=File.Open(d.Folder.File("szkic/szkic.json"),FileMode.Open,FileAccess.Read,FileShare.Read)){
    r.Description="V2";await r.DraftSaving;d.Dialogs.Answers.Enqueue("Wróć do zgłoszenia");
    Print($"DRAFT lock closed={await r.CloseAsync()} prompts={d.Dialogs.Questions.Count} hasOld={d.Queue.LoadDraft()!.Report.Description!="V2"}");
   }
   Print($"DRAFT unlocked closed={await r.CloseAsync()} recovered={d.Queue.LoadDraft()!.Report.Description=="V2"}");
  }
  {
   using var d=new Desk(A);var g=d.GitHub;g.Repositories["ktos/repo"]["private"]=false;var j=g.Add("A","X");
   var l=d.NewList();await l.StartAsync();l.Select(l.Rows);await l.EditCommand.ExecuteAsync(null);var ed=d.Dialogs.Edit!;ed.Description="V1";
   d.Dialogs.Answers.Enqueue("Zapisz publicznie");g.Before=x=>x.Method=="PATCH"?FakeGitHub.Reply(403,"refused"):null;
   await ed.SaveCommand.ExecuteAsync(null);bool error=ed.Problem!=null;
   g.Before=null;ed.Description="V2";await ed.SaveCommand.ExecuteAsync(null);Print($"EDIT-public firstError={error} prompts={d.Dialogs.Questions.Count} V2={j["body"]!.ToString()=="V2"}");
   await l.CloseAsync();
  }
  {
   using var d=new Desk(A);var g=d.GitHub;g.Add("A","X");
   var l=d.NewList();await l.StartAsync();l.Select(l.Rows);l.ReplyCommand.Execute(null);var de=l.Details!;de.ReplyText="REPLY";
   g.After=x=>{if(x.Method=="POST"&&x.Path.EndsWith("/comments"))throw new HttpRequestException("lost");};
   await de.SendReplyCommand.ExecuteAsync(null);g.After=null;Tick(d);
   g.Before=x=>x.Method=="GET"&&x.Path.EndsWith("/comments")?FakeGitHub.Json(200,new JsonArray()):null;
   await de.SendReplyCommand.ExecuteAsync(null);Print($"REPLY stale POST={g.Sent("POST","/comments").Count()} created={g.Comments["ktos/repo#1"].Count}");await l.CloseAsync();
  }
  {
   using var d=new Desk(A);var g=d.GitHub;var r=await d.TypedAsync();d.Clipboard.Content=[new AttachmentSource("large.bin",false,()=>new MemoryStream(new byte[25*1024*1024]))];var t=Stopwatch.StartNew();
   await r.PasteCommand.ExecuteAsync(null);await r.DraftSaving;t.Stop();Print($"LARGE accepted={r.Attachments.Single().Size} draft={d.Queue.LoadDraft()!.Report.Attachments.Single().Size} ms={t.ElapsedMilliseconds}");
   await r.CloseAsync();
  }
 }

 sealed class Icon:ITrayIcon { public bool Show()=>true;public void Hide(){}public bool Renew()=>true; }
 sealed class Screen:IScreenState {public bool AcceptsNotifications=>true;}
 static IEnumerable<DependencyObject> Controls(DependencyObject node) {
  yield return node;for(int i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(node);i++)
  foreach(var child in Controls(System.Windows.Media.VisualTreeHelper.GetChild(node,i)))yield return child;
 }
 static async Task ShowHidden(Window w) {
  w.BeginAnimation(UIElement.OpacityProperty,null);w.Opacity=0;w.ShowActivated=false;w.ShowInTaskbar=false;w.Topmost=false;
  w.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);w.UpdateLayout();
  var buttons=Controls(w).OfType<Button>().ToList();
  Print("WPF "+w.GetType().Name+" loaded="+w.IsLoaded+" buttons="+buttons.Count+" bound="+buttons.Count(b=>b.Command!=null));
 }
 static async Task Invoke(ICommand cmd,object? param=null) {
  if(!cmd.CanExecute(param))throw new Exception("command disabled");
  if(cmd is IAsyncRelayCommand ac)await ac.ExecuteAsync(param);else cmd.Execute(param);
  await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
 }
 static async Task Click(Window w,ICommand cmd) {
  var btn=Controls(w).OfType<Button>().First(b=>b.Command==cmd);
  if(!btn.IsEnabled)throw new Exception("button disabled");
  await Invoke(btn.Command,btn.CommandParameter);
 }
 static async Task Windows(){
  using var d=new Desk(A,B);var g=d.GitHub;
  try{var box=new FixSpark.DpapiSecretBox();var data=box.Protect(Sample.Token);Print($"DPAPI roundtrip={box.Unprotect(data)==Sample.Token} plain={data.Contains(Sample.Token)}");}catch(Exception e){Print("DPAPI "+e.GetType().Name);}
  var tray=new Tray(d.Settings,new Icon());var l=d.NewList();
  g.Add("One","Body");g.Add("Two","Opis",repository:"ktos/pliki");
  var m=new FixSpark.MainWindow(l,tray);tray.Window=m;await ShowHidden(m);
  await Desk.UntilAsync(()=>!l.IsLoading&&l.Rows.Count==2);await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
  var lv=(ListView)m.FindName("IssueList");lv.SelectedItem=l.Rows.Single(x=>x.Title=="Two");await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
  ICommand KeyCmd(Key key,ModifierKeys mods=ModifierKeys.None)=>m.InputBindings.OfType<KeyBinding>().Single(x=>x.Key==key&&x.Modifiers==mods).Command!;
  Print($"WPF select={l.SelectedRows.Single().Title} detail={l.Details?.Row.Title} F2={KeyCmd(Key.F2)==l.EditCommand} F5={KeyCmd(Key.F5)==l.RefreshCommand} CtrlN={KeyCmd(Key.N,ModifierKeys.Control)==l.NewReportCommand}");
  await Invoke(KeyCmd(Key.N,ModifierKeys.Control));await Invoke(KeyCmd(Key.F2));var edit=new FixSpark.EditIssueWindow(d.Dialogs.Edit!);await ShowHidden(edit);Print($"WPF edit={d.Dialogs.Edit!.Title} reports={d.Dialogs.ReportsShown}");edit.Close();
  using var note=new NotificationsViewModel(l,d.Settings,new Screen(),d.Dialogs,d.Time);d.Time.Endless.Add(TimeSpan.FromSeconds(10));
  Tick(d);g.Add("Three","New");await Invoke(KeyCmd(Key.F5));Print($"WPF F5 rows={lv.Items.Count} notifications={note.Items.Count}");
  var nw=(Window)Activator.CreateInstance(typeof(FixSpark.NotificationWindow),BindingFlags.Instance|BindingFlags.NonPublic,null,[note],null)!;await ShowHidden(nw);
  if(note.Single!=null){note.ShowListCommand.Execute(null);Print("WPF note selected="+l.SelectedRows.Single().Title);}nw.Close();
  l.Select([l.Rows.Single(x=>x.Title=="One")]);
  await Invoke(l.PromptCommand);var ai=new FixSpark.AiPromptWindow(d.Dialogs.Prompt!);await ShowHidden(ai);d.Dialogs.Prompt!.SaveModel=false;await Click(ai,d.Dialogs.Prompt.CopyCommand);Print("WPF prompt copied="+(d.Clipboard.Text==d.Dialogs.Prompt.Preview));ai.Close();
  var r=d.Report;var rw=new FixSpark.ReportWindow(r);await ShowHidden(rw);await Desk.UntilAsync(()=>!r.IsBusy&&r.Program!=null);await r.Checking;
  ((TextBox)rw.FindName("TitleBox")).Text="WINDOW";((TextBox)rw.FindName("DescriptionBox")).Text="BODY";
  await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);await r.DraftSaving;await Click(rw,r.PreviewCommand);
  var pw=new FixSpark.PreviewWindow{DataContext=d.Dialogs.Preview};await ShowHidden(pw);
  Print($"WPF preview title={d.Dialogs.Preview?.Title} body={d.Dialogs.Preview?.Body.Contains("BODY")} posts={Post(g)}");((Button)pw.FindName("CloseButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Print("WPF preview closed="+!pw.IsVisible);
  g.Before=_=>throw new HttpRequestException("offline");await Click(rw,r.SendCommand);await r.LastSend;await r.Checking;await r.DraftSaving;
  Snap(d,"WPF queued");await Invoke(KeyCmd(Key.F5));Print($"WPF offline problem={l.Problems.Count} queue={l.Sending.Items.Count} retry={l.Sending.Items[0].CanRetry}");
  rw.Close();await Desk.UntilAsync(()=>!rw.IsVisible);
  await d.Settings.UpdateAsync(x=>x with {CloseToTray=true});m.Close();Print($"WPF tray hidden={m.IsHidden} queue={l.Sending.Items.Count}");m.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);g.Before=null;
  var item=l.Sending.Items.Single();await Click(m,l.Sending.RetryCommand);await Desk.UntilAsync(()=>l.Rows.Any(row=>row.Title=="Zgłoszenie"));await l.CacheSaving;Snap(d,$"WPF resume visible={m.IsVisible} done={item.IsDone} list={lv.Items.Count}");
  var sw=new FixSpark.SettingsWindow(d.NewSettings());await ShowHidden(sw);sw.Close();
  var add=new AddRepositoriesViewModel(new RepositoryList(new GitHubClient(d.Http,d.Time)),[],d.Dialogs,d.Time);
  var aw=new FixSpark.AddRepositoriesWindow(add);await ShowHidden(aw);g.Visible[Sample.Token]=[FakeGitHub.Listed("ktos/repo"),FakeGitHub.Listed("ktos/pliki")];((PasswordBox)aw.FindName("TokenBox")).Password=Sample.Token;await add.Loading;add.SelectAllCommand.Execute(null);Print($"WPF repo rows={add.Rows.Count} select={add.Rows.Count(x=>x.IsSelected)}");aw.Close();
  d.Backups.Make(BackupReason.Daily);var restore=new RestoreViewModel(d.Backups,d.Dialogs,d.Backups.Folder);var bw=new FixSpark.RestoreWindow(restore);await ShowHidden(bw);await Desk.UntilAsync(()=>restore.Content!=null);Print($"WPF backup count={restore.Rows.Count} settings={restore.WithSettings} queued={restore.WithWaiting}");bw.Close();
  var msg=new FixSpark.MessageWindow("Test","Text",["OK","Cancel"]);await ShowHidden(msg);Controls(msg).OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Print($"WPF message={msg.Answer}");
  var update=new FixSpark.UpdatingWindow();await ShowHidden(update);update.Close();Print("WPF holds="+update.IsVisible);update.Finish();
  tray.IsQuitting=true;m.Close();await Desk.UntilAsync(()=>!m.IsVisible);
  d.Time.Endless.Add(TimeSpan.FromSeconds(1));var r2=d.NewReport();var w2=new FixSpark.ReportWindow(r2);await ShowHidden(w2);await Desk.UntilAsync(()=>!r2.IsBusy&&r2.Program!=null);await r2.Checking;
  r2.Title="LAST";
  var ending=(SessionEndingCancelEventArgs)Activator.CreateInstance(typeof(SessionEndingCancelEventArgs),BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,null,new object[]{ReasonSessionEnding.Logoff},null)!;
  typeof(FixSpark.ReportWindow).GetMethod("OnSessionEnding",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(w2,[w2,ending]);
  Print($"WPF session cancelled={ending.Cancel}");
  await Desk.UntilAsync(()=>r2.CanEndSession);
  w2.Close();
  Print($"WPF simulatedSession closed={!w2.IsVisible} saved={d.Queue.LoadDraft()?.Report.Title=="LAST"} pending={!r2.DraftSaving.IsCompleted}");
 }
 static int WpfMain(){
  Assembly.SetEntryAssembly(typeof(FixSpark.App).Assembly);
  var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
  app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/FixSpark;component/Theme.xaml",UriKind.Relative)});
  app.DispatcherUnhandledException+=(_,e)=>{Print("WPF-ERROR "+e.Exception);e.Handled=true;app.Shutdown(1);};
  app.Startup+=async (_,_)=>{try{await Windows();app.Shutdown(0);}catch(Exception e){Print("ERROR "+e);app.Shutdown(1);}};
  return app.Run();
 }
 static async Task<int> Run(string[] args){
  CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;int errors=0;
  foreach(var name in args)try{
   await (Task)typeof(Lab).GetMethod(name,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,null)!;
  }catch(Exception e){Print("ERROR "+name+" "+e);errors++;}
  return errors;
 }
 [STAThread] public static int Main(string[] args) {
  if(args.Contains("Windows"))return WpfMain();
  return Run(args).GetAwaiter().GetResult();
 }
}
