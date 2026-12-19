using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Win32;
using ProxyDock.Core.Services;
using ProxyDock.Infrastructure.Launching;

if (Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control","ContainerType",null) is not 4 ||
    !Directory.Exists(@"C:\Users\WDAGUtilityAccount")) return 2;
var dir = AppContext.BaseDirectory;
string Exe(string name) => Path.Combine(dir, name + ".exe");
Process Launch(string name, params string[] arguments)
{
    var info = new ProcessStartInfo(Exe(name)) { UseShellExecute = false, CreateNoWindow = true };
    foreach (var arg in arguments) info.ArgumentList.Add(arg);
    return Process.Start(info)!;
}
const string output = @"C:\Evidence\";
if (args.Length == 2)
{
    var name = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
    using var file = new StreamWriter(output + args[0] + "-" + name + ".csv") { AutoFlush = true };
    file.WriteLine("flow,index,ms,result,local");
    async Task Measure(string flow, Func<Task<string>> action)
    {
        int samples = args[0] == "continuity" ? 150 : 20;
        for (int i=0;i<samples;i++)
        {
            var watch=Stopwatch.StartNew();
            string result="ok",address="";
            try { address = await action(); } catch(Exception ex) { result=ex.GetType().Name; }
            lock(file) file.WriteLine(FormattableString.Invariant($"{flow},{i},{watch.Elapsed.TotalMilliseconds:F2},{result},{address}"));
            if (i==2 && result!="ok" && watch.Elapsed.TotalSeconds>2) break;
            await Task.Delay(180);
        }
    }
    async Task Udp(string label)
    {
        using var client=new UdpClient(AddressFamily.InterNetwork);
        client.Connect(IPAddress.Parse(args[1]),3478);
        await Measure(label,async () =>
        {
            byte[] packet=[0,1,0,0,0x21,0x12,0xa4,0x42,..RandomNumberGenerator.GetBytes(12)];
            using var timeout=new CancellationTokenSource(2500);
            await client.SendAsync(packet,timeout.Token);
            var response=await client.ReceiveAsync(timeout.Token);
            if(response.Buffer.Length<20 || response.Buffer[0]!=1 || response.Buffer[1]!=1 ||
               !response.Buffer.AsSpan(4,16).SequenceEqual(packet.AsSpan(4))) throw new IOException();
            return client.Client.LocalEndPoint!.ToString()!;
        });
    }
    string socket="";
    using var handler=new SocketsHttpHandler { UseProxy=false,AllowAutoRedirect=false,
        ConnectCallback=async (c,t) =>
        {
            var tcp=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
            try
            {
                await tcp.ConnectAsync(IPAddress.Parse("1.1.1.1"),443,t);
                socket=tcp.LocalEndPoint!.ToString()!;
                return new NetworkStream(tcp,true);
            }
            catch { tcp.Dispose(); throw; }
        }};
    using var http=new HttpClient(handler) {Timeout=TimeSpan.FromSeconds(4)};
    await Task.WhenAll(Udp("stun1"),Udp("stun2"),Measure("https",async () =>
    {
        using var response=await http.GetAsync("https://1.1.1.1/");
        if ((int)response.StatusCode is not (200 or 301 or 302)) throw new IOException();
        return socket;
    }));
    return 0;
}
using var log=new StreamWriter(output+"session.txt"){AutoFlush=true};
try
{
    var ip=(await Dns.GetHostAddressesAsync("stun.cloudflare.com",AddressFamily.InterNetwork))[0].ToString();
    foreach (var name in new[]{"selected","ordinary","second"}) File.Copy(Environment.ProcessPath!,Exe(name),true);
    using var server=Launch("upstream","run","-c",Path.Combine(dir,"upstream.json"));
    await Task.Delay(1200);
    if (server.HasExited) throw new Exception("Upstream failed.");
    void State(string phase)
    {
        log.WriteLine(phase);
        foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces().Where(a=>a.OperationalStatus==OperationalStatus.Up))
            log.WriteLine($"{adapter.Name} DNS {string.Join(",", adapter.GetIPProperties().DnsAddresses.Select(a=>a.ToString()))}");
    }
    var rules=new[]{new TunnelRule{Paths=[Exe("selected")],Server="127.0.0.1",Port=11080,KillSwitch=true},
        new TunnelRule{Paths=[Exe("second")],Server="127.0.0.1",Port=11080,KillSwitch=false}};
    using var session=new TunnelTransport();
    bool stability = args is ["stability"];
    if (stability)
        foreach(var rule in rules) { rule.Login="fixture"; rule.Password="bench-only"; }
    async Task Pair(string phase)
    {
        State(phase);
        using var a=Launch("selected",phase,ip);
        using var b=Launch("ordinary",phase,ip);
        await Task.WhenAll(a.WaitForExitAsync(),b.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(60));
        if(a.ExitCode!=0 || b.ExitCode!=0) throw new Exception("Probe error");
    }
    await Pair("baseline");
    using var existing = stability ? Launch("ordinary","continuity",ip) : null;
    if (existing != null) await Task.Delay(2500);
    var watch=Stopwatch.StartNew();
    await session.ConnectAsync(rules,default);
    log.WriteLine("ready ms "+watch.ElapsedMilliseconds);
    using var engine=Process.GetProcessesByName("sing-box").Single();
    var cpu=engine.TotalProcessorTime;
    var during=Pair("tunnel");
    await Task.Delay(1500);
    await session.ConnectAsync(rules,default);
    using var second=Launch("second","tunnel",ip);
    await during;
    await second.WaitForExitAsync();
    log.WriteLine($"engine CPU ms {(engine.TotalProcessorTime-cpu).TotalMilliseconds} RSS {engine.WorkingSet64} elapsed {watch.ElapsedMilliseconds}");
    await engine.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    await Task.Delay(2000);
    await Pair("restored");
    if (existing != null) await existing.WaitForExitAsync();
    if (args is ["crash"])
    {
        await session.ConnectAsync(rules,default);
        using var current=Process.GetProcessesByName("sing-box").Single();
        current.Kill();
        await current.WaitForExitAsync();
        await Task.Delay(2000);
        void Processes()
        {
            foreach(var proc in Process.GetProcesses().Where(p=>p.ProcessName is "ProxyDock.Host" or "Guard" or "sing-box"))
                log.WriteLine($"survivor {proc.ProcessName} {proc.Id}");
        }
        Processes();
        State("crash");
        using var blocked=Launch("selected","crash",ip);
        using var control=Launch("ordinary","crash",ip);
        await Task.WhenAll(blocked.WaitForExitAsync(),control.WaitForExitAsync());
        Processes();
        using var recovery=Launch("ProxyDock.Host","recover");
        await recovery.WaitForExitAsync();
        log.WriteLine("recover "+recovery.ExitCode);
        if(recovery.ExitCode!=0) throw new Exception("Recovery failure");
        await Pair("recovered");
    }
    log.WriteLine("done");
    return 0;
}
catch(Exception e) { log.WriteLine(e); return 1; }
