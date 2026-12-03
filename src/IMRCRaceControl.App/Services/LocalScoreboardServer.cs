using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;
namespace IMRCRaceControl.Services;
/// <summary>Read-only LAN scoreboard. No files or control commands.</summary>
public sealed class LocalScoreboardServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<Task<string>> _snapshot;
    public string Url { get; }
    public LocalScoreboardServer(Func<Task<string>> snapshot)
    {
        _snapshot=snapshot;
        _listener=new TcpListener(IPAddress.Any,8787);
        _listener.Start(); Url="http://127.0.0.1:8787/";
        _=Run();
    }
    public static string[] NetworkUrls() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses)
        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
        .Select(a => $"http://{a.Address}:8787/").Distinct().ToArray();

    private async Task Run()
    {
        try { while(!_stop.IsCancellationRequested) {
            using var client=await _listener.AcceptTcpClientAsync(_stop.Token);
            try {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(_stop.Token); timeout.CancelAfter(3000);
                var stream=client.GetStream(); var bytes=new byte[4096]; var count=await stream.ReadAsync(bytes,timeout.Token);
                var request=Encoding.ASCII.GetString(bytes,0,count).Split('\r','\n')[0];
                var json=request.StartsWith("GET /state ",StringComparison.Ordinal);
                var page=request.StartsWith("GET / ",StringComparison.Ordinal);
                var body=json?await _snapshot():page?Html:"Not found";
                var payload=Encoding.UTF8.GetBytes(body);
                var header=Encoding.ASCII.GetBytes($"HTTP/1.1 {(json||page?"200 OK":"404 Not Found")}\r\nContent-Type: {(json?"application/json":"text/html")}; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(header,timeout.Token); await stream.WriteAsync(payload,timeout.Token);
            } catch(Exception ex) when(ex is not OutOfMemoryException) { if(!_stop.IsCancellationRequested) DecoderDiagnostics.Write("LOCAL BOARD",ex.Message); }
        }} catch(OperationCanceledException) {} catch(SocketException) when(_stop.IsCancellationRequested) {}
    }
    public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    private const string Html="""
<!doctype html><html><head><meta name="viewport" content="width=device-width,initial-scale=1"><title>IMRC Spectator Dashboard</title><style>
*{box-sizing:border-box}body{margin:8px;background:var(--DashboardBackgroundBrush,#10151d);color:var(--DashboardTextBrush,#fff);font:17px system-ui}header{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));grid-template-rows:auto auto auto;gap:1px 0;padding:4px 18px;background:var(--DashboardPanelBrush);border-radius:8px}.race-meta{grid-column:1/-1;grid-row:1;display:grid;grid-template-columns:repeat(3,minmax(0,1fr));align-items:center;font-size:14px;font-weight:700;opacity:.85;overflow-wrap:anywhere}#heatLabel{grid-column:2;text-align:center;font-size:12px;font-weight:600}.race-identity{grid-row:2;grid-column:1;min-width:0;text-align:center;align-self:center;padding:0 8px}h1{font-size:clamp(20px,2.6vw,34px);line-height:1.15;margin:0;overflow-wrap:anywhere}#subtitle{font-size:13px;font-weight:600;opacity:.85;overflow-wrap:anywhere}.race-timing{grid-row:2;grid-column:2;min-width:0;text-align:center;border-left:1px solid color-mix(in srgb,currentColor 22%,transparent);padding:0 8px;align-self:center}#clockCaption{font-size:11px;font-weight:600;opacity:.75}#clock{font-size:clamp(24px,3vw,36px);line-height:1.12;font-weight:700;font-variant-numeric:tabular-nums;overflow-wrap:anywhere}#status{grid-row:3;grid-column:1;font-size:12px;font-weight:700;opacity:.8;overflow-wrap:anywhere;min-width:0}#raceLabel{grid-row:3;grid-column:2;text-align:right;font-size:14px;font-weight:700;opacity:.85;overflow-wrap:anywhere}header:has(.race-identity[hidden]) .race-timing,header:has(.race-timing[hidden]) .race-identity{grid-column:1/-1;border-left:0}@media(max-width:600px){header{padding:4px 8px}.race-meta,#raceLabel{font-size:12px}#heatLabel{font-size:11px}.race-identity,.race-timing{padding:0 4px}}#next{color:white;background:var(--AccentDarkBrush,#7e2e35)!important;overflow:hidden;padding:10px;margin:7px 0;background:var(--DashboardPanelBrush);white-space:nowrap}#next span{display:inline-block}#next.scroll span{animation:scroll 22s linear infinite}@keyframes scroll{from{transform:translateX(100vw)}to{transform:translateX(-100%)}}main{display:grid;grid-template-columns:minmax(0,1fr);gap:8px}main.overall{grid-template-columns:minmax(0,3fr) minmax(290px,1fr)}.box{overflow:auto;background:var(--DashboardPanelBrush);padding:5px;border-radius:8px}table{border-collapse:collapse;width:100%;white-space:nowrap}td,th{padding:8px;text-align:center;border-bottom:1px solid #526178}th{font-size:12px}td{height:56px;font-weight:600;background:var(--DashboardRowBrush)}tr:nth-child(even) td{background:var(--DashboardAlternateRowBrush)}.name{display:block;min-width:160px;padding:8px 4px;border:2px solid transparent;border-radius:6px}.unchecked .name{border-color:var(--DashboardCheckInGlowBrush)}.crossing .name{border-color:var(--DriverCrossingBrush)}.underline .crossing .name{border-width:0 0 3px;border-radius:0}.minimum .name,.underline .minimum .name{border-color:var(--DashboardMinimumLapGlowBrush);border-width:2px;border-radius:6px}.fastest td{background:var(--DashboardFastestLapHighlightBrush);color:var(--DashboardFastestLapHighlightTextBrush)}.finished-row td{background:var(--FinishedDriverBrush);color:var(--FinishedDriverContrastBrush)}.finished-text td{color:var(--FinishedDriverBrush)}td.best{background:var(--DashboardNewBestLapHighlightBrush)!important;color:var(--DashboardNewBestLapHighlightTextBrush)!important}.up{color:var(--DashboardPositionUpBrush)}.down{color:var(--DashboardPositionDownBrush)}.same{color:var(--DashboardPositionSameBrush)}h2{font-size:16px;margin:8px}.current{font-weight:900}#practice{display:grid;grid-template-columns:repeat(auto-fit,minmax(250px,1fr));gap:12px}.card{background:var(--DashboardPanelBrush);padding:16px;border-radius:8px}@media(max-width:950px){main.overall{grid-template-columns:1fr}}[hidden]{display:none!important}

html{height:100%;overflow:hidden}body{height:calc(100dvh - 16px);display:flex;flex-direction:column;overflow:hidden}#screen{flex:1;min-height:0;display:flex;flex-direction:column;overflow:hidden}#tools input[type=range]{width:150px;accent-color:#d62835}header,#next,#tools{flex:none}main{flex:1;min-height:0;grid-template-rows:minmax(0,1fr)}.box{min-height:0;min-width:0;overscroll-behavior:contain}#overall{display:flex;flex-direction:column;overflow:hidden}#overall h2,#overall p{flex:none}#projectionScroll{min-height:0;flex:1;overflow:auto;overscroll-behavior:contain}#board > section > table{zoom:var(--screenZoom,1)}#practice .card{zoom:var(--screenZoom,1)}body.zoom-header header{zoom:var(--screenZoom,1)}#projectionScroll table{zoom:calc(var(--overallZoom,1) * var(--screenZoom,1));font-size:13px}#projectionScroll td{height:40px;padding:6px}#projectionScroll thead{position:sticky;top:0;background:var(--DashboardPanelBrush);z-index:1}#practice{flex:1;min-height:0;overflow:auto}#tools{display:flex;justify-content:flex-end;gap:5px;align-items:center;padding:4px;font-size:13px;flex-wrap:wrap}#tools button{background:var(--DashboardPanelBrush,#263141);color:inherit;border:1px solid #526178;border-radius:4px;padding:4px 9px;cursor:pointer}@media(max-width:950px){main.overall{grid-template-rows:minmax(0,1fr) minmax(0,1fr)}}
.class-heading th{background:var(--DashboardPanelBrush);text-align:left;border-left:4px solid var(--class-color);padding:6px 9px;color:var(--DashboardTextBrush);font-size:13px}.class-driver{box-shadow:inset 4px 0 var(--class-color)}#projectionScroll td.driver-name{max-width:155px;overflow:hidden;text-overflow:ellipsis}
#trackRecord{background:#ffd54f;color:#1f2937;font-size:clamp(15px,2.2vw,28px);font-weight:800;text-align:center;padding:8px;margin-top:4px}</style></head><body><div id="screen"><header><div class="race-meta" id="raceMeta" hidden><div id="roundLabel"></div><div id="heatLabel"></div></div><div class="race-identity" id="raceIdentity"><h1 id="title">IMRC Race Control</h1><div id="subtitle" hidden></div></div><div class="race-timing" id="raceTiming"><div id="clockCaption">MASTER CLOCK</div><div id="clock"></div></div><div id="status">Connecting…</div><div id="raceLabel" hidden></div></header><div id="next"><span></span></div><main id="board"><section class="box"><table><thead id="heads"></thead><tbody id="rows"></tbody></table></section><aside class="box" id="overall"><h2>ESTIMATED OVERALL POSITION</h2><p id="info"></p><div id="projectionScroll"><table><thead><tr><th>POS</th><th>DRIVER</th><th>PACE / FINISH</th><th>MOVE</th></tr></thead><tbody id="projections"></tbody></table></div></aside></main><section id="practice" hidden></section><div id="trackRecord" role="status" hidden></div></div><nav id="tools" aria-label="Display zoom"><span>Drivers</span><label><input id="zoomHeader" type="checkbox" onchange="setHeaderZoom(this.checked)"> Include header</label><button onclick="adjustZoom('screen',-5)" aria-label="Zoom screen out">−</button><input id="screenSlider" type="range" min="50" max="150" step="5" value="100" aria-label="Screen zoom" oninput="setZoom('screen',this.value)"><span id="screenPercent"></span><button onclick="adjustZoom('screen',5)" aria-label="Zoom screen in">+</button><span>Overall</span><button onclick="adjustZoom('overall',-5)" aria-label="Zoom overall positions out">−</button><input id="overallSlider" type="range" min="50" max="150" step="5" value="100" aria-label="Overall positions zoom" oninput="setZoom('overall',this.value)"><span id="overallPercent"></span><button onclick="adjustZoom('overall',5)" aria-label="Zoom overall positions in">+</button><button onclick="resetZoom()">Reset</button></nav><script>
const el=id=>document.getElementById(id),text=(id,v)=>el(id).textContent=v??'';
function setHeaderZoom(value){document.body.classList.toggle('zoom-header',value);el('zoomHeader').checked=value;try{localStorage.setItem('imrc-zoom-header',String(value))}catch{}}
try{setHeaderZoom(localStorage.getItem('imrc-zoom-header')==='true')}catch{}
const zoom={screen:100,overall:100};
for(const k of Object.keys(zoom)){try{const n=Number(localStorage.getItem('imrc-'+k+'-zoom'));if(Number.isFinite(n)&&n>=50&&n<=150)zoom[k]=n}catch{}}
function applyZoom(){for(const k of Object.keys(zoom)){document.documentElement.style.setProperty('--'+k+'Zoom',zoom[k]/100);text(k+'Percent',zoom[k]+'%');el(k+'Slider').value=zoom[k];try{localStorage.setItem('imrc-'+k+'-zoom',zoom[k])}catch{}}}
function setZoom(k,n){zoom[k]=Math.max(50,Math.min(150,Math.round(Number(n)/5)*5));applyZoom()}
function adjustZoom(k,n){zoom[k]=Math.max(50,Math.min(150,zoom[k]+n));applyZoom()}
function resetZoom(){zoom.screen=100;zoom.overall=100;applyZoom()}applyZoom();

const fields={'POS':'Position','#':'CarNumber','DRIVER':'DriverName','LAPS':'Laps','LAST LAP':'LastLap','BEST LAP':'BestLapDisplay','CLOCK':'Clock','GAP LEADER':'GapToLeader','GAP BEHIND':'GapBehind','TOP 2':'Top2','TOP 3':'Top3','TOP 5':'Top5','AVG':'AverageLap','AVG 5':'Average5','AVG 10':'Average10','AVG 15':'Average15','CONSIST':'Consistency','PACE':'Pace','TOTAL':'TotalTime','STATUS':'Status'};
function cell(tr,value,tag='td'){const td=document.createElement(tag);td.textContent=value??'—';tr.append(td);return td}
function classColor(r){return /^#[0-9a-f]{6}$/i.test(r.ClassColor||'')?r.ClassColor:'#808080'}
function driverAccent(td,r){if(r.ClassGroupName){td.classList.add('class-driver');td.style.setProperty('--class-color',classColor(r))}}
function renderSections(target,entries,columnCount,makeRow){
 const groups=new Map();
 for(const row of entries){const key=row.ClassGroupName||'';if(!groups.has(key))groups.set(key,[]);groups.get(key).push(row)}
 const fragment=document.createDocumentFragment();
 for(const [name,group] of groups){
  if(name){const header=document.createElement('tr');header.className='class-heading';const label=cell(header,name,'th');label.colSpan=columnCount;label.style.setProperty('--class-color',classColor(group[0]));fragment.append(header)}
  for(const row of group)fragment.append(makeRow(row));
 }
 target.replaceChildren(fragment);
}
function render(d){for(const [k,v] of Object.entries(d.colors))document.documentElement.style.setProperty('--'+k,v);el('raceIdentity').hidden=d.showHeader===false;el('raceTiming').hidden=d.practice||d.showClock===false;el('next').hidden=d.showNext===false;text('title',d.className??d.title);text('subtitle',d.sessionDetail??d.subtitle);el('subtitle').hidden=!el('subtitle').textContent;text('roundLabel',d.roundLabel);text('heatLabel',d.heatLabel);text('raceLabel',d.raceLabel);el('raceMeta').hidden=d.showHeader===false||d.practice||!d.roundLabel;el('raceLabel').hidden=d.showHeader===false||d.practice||!d.raceLabel;text('clockCaption',d.clockCaption||'MASTER CLOCK');text('clock',d.clock);text('status',d.practice?'PRACTICE':d.state);el('trackRecord').hidden=d.practice||!d.trackRecord;if(el('trackRecord').textContent!==(d.trackRecord||''))text('trackRecord',d.trackRecord||'');const n=el('next');n.hidden=!d.next||d.showNext===false;if(d.next){n.firstElementChild.textContent=d.next.Heading+' • '+d.next.Names;n.classList.add('scroll')}el('board').hidden=d.practice;el('practice').hidden=!d.practice;el('board').className=(d.showOverall?'overall ':'')+(d.crossingStyle==='Underline'?'underline':'');el('overall').hidden=!d.showOverall;text('info',d.projectionInfo);
const h=document.createElement('tr');for(const c of d.columns)cell(h,c==='GAP BEHIND'?'GAP AHEAD':c,'th');el('heads').replaceChildren(h);
renderSections(el('rows'),d.rows,d.columns.length,r=>{const tr=document.createElement('tr');tr.className=[!r.IsCheckedIn?'unchecked':'',r.IsMinimumLapViolationGlow?'minimum':'',r.IsLastPassing?'crossing':'',r.IsFastestLap?'fastest':'',r.IsFinished?(d.finishedStyle==='Row'?'finished-row':d.finishedStyle==='Text'?'finished-text':''):''].join(' ');for(const c of d.columns){const td=cell(tr,r[fields[c]]);if(c==='POS'&&r.IsFinished){const span=document.createElement('span');span.textContent=r.Position;span.style.cssText='display:block;border:2px solid #FFD54F;border-radius:6px;padding:8px 4px';td.replaceChildren(span)}if(c==='#'&&r.ShowClass&&/^#[0-9a-f]{6}$/i.test(r.ClassColor||'')){td.style.border='3px solid '+r.ClassColor}if(c==='DRIVER'){const span=document.createElement('span');span.className='name';span.textContent=(r.IsCheckedIn?'✓ ':'')+r.DriverName;td.replaceChildren(span);driverAccent(td,r)}if(c==='BEST LAP'&&r.IsNewPersonalBest)td.className='best'}return tr});
renderSections(el('projections'),d.projections,4,r=>{const tr=document.createElement('tr');if(r.IsCurrentHeat)tr.className='current';cell(tr,r.ProjectedPositionDisplay);const driver=cell(tr,r.DriverName);driver.className='driver-name';driver.title=r.DriverName;driverAccent(driver,r);cell(tr,r.PaceFinish);const move=cell(tr,r.MovementDisplay);move.className=(r.MovementState||'').toLowerCase();return tr});
const cards=document.createDocumentFragment();for(const r of d.practices){const card=document.createElement('article');card.className='card';const h=document.createElement('h2');h.textContent=r.name;card.append(h);for(const t of [r.laps+' laps','Last '+r.last+' • Best '+r.best,'Average '+r.average,...r.stats.map(s=>s.label+': '+s.value)]){const p=document.createElement('p');p.textContent=t;card.append(p)}cards.append(card)}el('practice').replaceChildren(cards)}
async function update(){try{const r=await fetch('/state',{cache:'no-store',signal:AbortSignal.timeout(3000)});if(!r.ok)throw Error();render(await r.json())}catch{text('status','DISCONNECTED — last received timing')}setTimeout(update,100)}update();
</script></body></html>
""";
}
