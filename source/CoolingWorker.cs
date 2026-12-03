// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using LibreHardwareMonitor.Hardware;

internal static class CoolingWorker
{
    internal static int Run()
    {
        AttachSensors();
        using(var input=new StreamReader(Console.OpenStandardInput()))
        using(var output=new StreamWriter(Console.OpenStandardOutput()) { AutoFlush=true })
        {
            var sensors=new BoardReadings();
            return RunSession(async()=>
            {
                string line=await input.ReadLineAsync().ConfigureAwait(false);
                return String.IsNullOrEmpty(line) || line.Length>4096?null:
                    BenchJson.Read<CoolingCommand>(Convert.FromBase64String(line));
            },frame=>output.WriteLine(Convert.ToBase64String(BenchJson.Bytes(frame))),sensors.Merge);
        }
    }

    internal static int RunSession(Func<Task<CoolingCommand>> read,Action<ThermalFrame> send,Action<ThermalFrame> sensors=null)
    {
        using(var lockout=OpenControlLock())
        using(var nvidia=new NvidiaCooling())
        using(var board=sensors==null?new BoardCooling(BoardCoolingProfile.Current()):null)
        {
            bool acquired=false;
            var governor=new CoolingGovernor((id,duty)=>acquired &&
                (BoardCooling.IsBoardId(id)?board!=null && board.Set(id,duty):nvidia.Set(id,duty)));
            var system=new WindowsMeters();
            try
            {
                while(true)
                {
                    // Closing the window, losing its pipe or missing repeated heartbeats releases ownership.
                    var request=ReadWhileManaged(read,governor,nvidia,board);
                    if(request==null || !request.Allowed || request.Op=="quit")break;
                    bool takingControl=request.TakesControl;
                    if(takingControl && !acquired && lockout!=null)
                    {
                        try {acquired=lockout.WaitOne(0);}
                        catch(AbandonedMutexException){acquired=true;}
                    }
                    var frame=new ThermalFrame();
                    system.Read(frame);
                    nvidia.Read(frame);
                    if(board!=null && (request.BoardTelemetry || BoardCooling.IsBoardId(request.Fan) || board.Holding))board.Read(frame);
                    if(sensors!=null)sensors(frame);
                    frame.ThroughAccess=sensors==null;
                    nvidia.MarkUnavailable(frame);
                    if(takingControl && !acquired)frame.Notice="Охлаждение уже открыто в другом окне Blackout.";
                    else governor.Sample(frame,request);
                    if(takingControl && acquired && !frame.Applied)
                    {
                        nvidia.MarkUnavailable(frame);
                        var failed=frame.Fans.FirstOrDefault(f=>f.Id==request.Fan);
                        if(failed!=null && failed.ControlProblem!=null)frame.Notice=failed.ControlProblem;
                    }
                    if(acquired && !governor.Active) {lockout.ReleaseMutex(); acquired=false;}
                    send(frame);
                }
            }
            catch(IOException) { }
            catch(ObjectDisposedException) { }
            catch(TimeoutException) { }
            catch(AggregateException e)
            {
                var cause=e.GetBaseException();
                if(!(cause is IOException || cause is ObjectDisposedException || cause is OperationCanceledException))throw;
            }
            finally
            {
                // Keep retrying for a short window if the GPU is momentarily unavailable.
                for(int i=0; governor.Active && i<6; i++)
                {
                    var closing=new ThermalFrame();
                    nvidia.Read(closing);
                    if(board!=null && board.Holding)board.Read(closing,true);
                    governor.Sample(closing,new CoolingCommand{Op="reset-all"});
                    if(!governor.Active)break;
                    Thread.Sleep(400);
                }
                if(acquired)
                {
                    if(board!=null)board.Dispose();
                    lockout.ReleaseMutex();
                }
            }
        }
        return 0;
    }

    private const string ControlLock=@"Global\BlackoutCoolingV1";
    private static Mutex OpenControlLock()
    {
        try
        {
            return Mutex.OpenExisting(ControlLock,MutexRights.Synchronize|MutexRights.Modify);
        }
        catch(WaitHandleCannotBeOpenedException)
        {
            var acl=new MutexSecurity();
            acl.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid,null),
                MutexRights.Synchronize|MutexRights.Modify,AccessControlType.Allow));
            acl.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),MutexRights.FullControl,AccessControlType.Allow));
            using(var current=WindowsIdentity.GetCurrent())
                acl.AddAccessRule(new MutexAccessRule(current.User,MutexRights.FullControl,AccessControlType.Allow));
            try {bool created;return new Mutex(false,ControlLock,out created,acl);}
            catch(UnauthorizedAccessException)
            {
                try{return Mutex.OpenExisting(ControlLock,MutexRights.Synchronize|MutexRights.Modify);}
                catch(UnauthorizedAccessException){return null;}
                catch(WaitHandleCannotBeOpenedException){return null;}
            }
        }
        catch(UnauthorizedAccessException){return null;}
    }

    private static CoolingCommand ReadWhileManaged(Func<Task<CoolingCommand>> read,CoolingGovernor governor,NvidiaCooling nvidia,BoardCooling board)
    {
        var pending=read();
        var clock=Stopwatch.StartNew();
        int lease=governor.Active?6500:12000;
        while(clock.ElapsedMilliseconds<lease)
        {
            int end=governor.UntilNextTestEnd;
            int wait=Math.Max(1,Math.Min(lease-(int)clock.ElapsedMilliseconds,governor.Active?Math.Min(850,end):end));
            if(pending.Wait(wait))return pending.GetAwaiter().GetResult();
            if(governor.Active)
            {
                var frame=new ThermalFrame();
                nvidia.Read(frame);
                if(board!=null && board.Holding)board.Read(frame);
                governor.Sample(frame,new CoolingCommand());
            }
        }
        return null;
    }

    internal static void AttachSensors(){AppDomain.CurrentDomain.AssemblyResolve+=ResolveSensorLibrary;}
    private static Assembly ResolveSensorLibrary(object sender,ResolveEventArgs args)
    {
        string name=new AssemblyName(args.Name).Name;
        if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0) return null;
        using(var stream=typeof(CoolingWorker).Assembly.GetManifestResourceStream("Blackout.Sensors."+name+".dll"))
        {
            if(stream==null)return null;
            return Assembly.Load(ProcessBench.Bounded(stream,4*1024*1024));
        }
    }
}

internal sealed class BoardReadings
{
    private Task<ThermalFrame> pending;
    private ThermalFrame recent;
    private DateTime sampled,requested;
    private Computer computer;
    private bool tried, motherboard, windowsGpu;
    private readonly EnumerationOptions wmiTimeout=new EnumerationOptions {Timeout=TimeSpan.FromMilliseconds(850),ReturnImmediately=true};

    internal void Merge(ThermalFrame frame)
    {
        var now=DateTime.UtcNow;
        if(pending!=null && pending.IsCompleted)
        {
            if(pending.Status==TaskStatus.RanToCompletion){recent=pending.Result;sampled=now;}
            pending=null;
        }
        if(pending==null && (now-requested).TotalSeconds>=3)
        {
            windowsGpu=!frame.Meters.Any(m=>m.Id.EndsWith("/load",StringComparison.Ordinal));
            requested=now;
            pending=Task.Run((Func<ThermalFrame>)Read);
        }
        if(recent==null || (now-sampled).TotalSeconds>8)return;
        frame.Meters.AddRange(recent.Meters);
        frame.Fans.AddRange(recent.Fans);
        frame.Board=recent.Board;
    }

    private ThermalFrame Read()
    {
        var frame=new ThermalFrame();
        try
        {
            if(!tried)
            {
                tried=true;
                motherboard=Lighting.IsAdministrator;
                computer=new Computer {IsCpuEnabled=true,IsMotherboardEnabled=motherboard};
                computer.Open();
            }
            if(computer!=null)
                foreach(var item in computer.Hardware)Hardware(item,frame);
        }
        catch(Exception e)
        {
            if(e is OutOfMemoryException || e is StackOverflowException)throw;
            computer=null;
        }
        if(!frame.Fans.Any(f=>f.Group!="Graphics")) FindWmiSensors(frame);
        if(windowsGpu) ReadWindowsGpu(frame);
        return frame;
    }

    private static void Hardware(IHardware hardware,ThermalFrame frame)
    {
        hardware.Update();
        if(hardware.HardwareType==HardwareType.Motherboard)frame.Board=hardware.Name;
        foreach(var sensor in hardware.Sensors)
        {
            if(!sensor.Value.HasValue || Single.IsNaN(sensor.Value.Value) || Single.IsInfinity(sensor.Value.Value))continue;
            string id=sensor.Identifier.ToString();
            float value=sensor.Value.Value;
            if(sensor.SensorType==SensorType.Temperature && value>0 && value<150 &&
                (hardware.HardwareType!=HardwareType.Cpu || sensor.Name.IndexOf("Package",StringComparison.OrdinalIgnoreCase)>=0 ||
                    sensor.Name.IndexOf("Tctl",StringComparison.OrdinalIgnoreCase)>=0))
                frame.Meter(id,sensor.Name,"°C",value);
            if(sensor.SensorType==SensorType.Fan && value>=0 && value<60000)
                frame.Fans.Add(new FanReading {Id=id,Name=sensor.Name,Device=hardware.Name,Rpm=(int)Math.Round(value),RpmSource="LHM",SampledAt=Stopwatch.GetTimestamp(),Mode="read"});
        }
        foreach(var child in hardware.SubHardware)Hardware(child,frame);
        // Computer.Close would restore Super I/O channels even in a read-only session.
        // This companion process therefore leaves driver handle cleanup to Windows on exit.
    }

    private void FindWmiSensors(ThermalFrame frame)
    {
        try
        {
            using(var query=new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
                "SELECT Identifier, Name, Value FROM Sensor WHERE SensorType = 'Fan' OR SensorType = 'Temperature'",wmiTimeout))
            using(var rows=query.Get())
                foreach(ManagementBaseObject row in rows)
                    using(row)
                    {
                        string id=row["Identifier"] as string, name=row["Name"] as string;
                        if(id==null || name==null || row["Value"]==null || id.IndexOf("nvidiagpu",StringComparison.OrdinalIgnoreCase)>=0)continue;
                        double value=Convert.ToDouble(row["Value"],System.Globalization.CultureInfo.InvariantCulture);
                        if(value<0 || Double.IsNaN(value) || Double.IsInfinity(value))continue;
                        if(id.Contains("/fan/") && value<60000)
                            frame.Fans.Add(new FanReading {Id="wmi"+id,Name=name,Device="LibreHardwareMonitor",Rpm=(int)Math.Round(value),RpmSource="LHM",SampledAt=Stopwatch.GetTimestamp(),Mode="read"});
                        else if(id.Contains("/temperature/") && value>0 && value<150 && !frame.Meters.Any(m=>m.Id==id))
                            frame.Meter(id,name,"°C",value);
                    }
        }
        catch(ManagementException) { }
        catch(UnauthorizedAccessException) { }
        catch(System.Runtime.InteropServices.COMException) { }
    }

    private void ReadWindowsGpu(ThermalFrame frame)
    {
        try
        {
            var engines=new Dictionary<string,double>();
            using(var query=new ManagementObjectSearcher(@"root\cimv2","SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine",wmiTimeout))
            using(var rows=query.Get())
                foreach(ManagementBaseObject row in rows)
                    using(row)
                    {
                        string s=row["Name"] as string;
                        int id=s==null?-1:s.IndexOf("luid_",StringComparison.OrdinalIgnoreCase);
                        if(id<0 || row["UtilizationPercentage"]==null)continue;
                        string engine=s.Substring(id);double current;
                        engines.TryGetValue(engine,out current);
                        engines[engine]=current+Convert.ToDouble(row["UtilizationPercentage"],System.Globalization.CultureInfo.InvariantCulture);
                    }
            if(engines.Count>0)frame.Meter("windows-gpu","GPU","%",Math.Min(100,engines.Values.Max()),100);
        }
        catch(ManagementException) { }
        catch(UnauthorizedAccessException) { }
        catch(System.Runtime.InteropServices.COMException) { }
    }
}

internal sealed class CoolingPipe : IDisposable
{
    private Process worker;
    private CoolingAccessClient access;
    private ThermalFrame localFrame;
    private long localStamp;
    private volatile bool disposed;
    internal async Task<ThermalFrame> Exchange(CoolingCommand request)
    {
        if(disposed)throw new ObjectDisposedException("CoolingPipe");
        if(access==null && (request.TakesControl || request.BoardTelemetry) &&
            !(localFrame!=null && localFrame.Managed) && CoolingAccess.Installed())
        {
            var opened=await CoolingAccessClient.Open().ConfigureAwait(false);
            if(disposed){opened.Dispose();throw new ObjectDisposedException("CoolingPipe");}
            access=opened;
        }
        var bridge=access;
        if(bridge==null)return await Local(request).ConfigureAwait(false);
        ThermalFrame frame=null;
        try {frame=await bridge.Exchange(request).ConfigureAwait(false);}
        catch(IOException)
        {
            bridge.Dispose();access=null;
            if(request.Op!="read" || disposed)throw;
        }
        if(frame==null)
        {
            if(!request.BoardTelemetry)return await Local(request).ConfigureAwait(false);
            var renewed=await CoolingAccessClient.Open().ConfigureAwait(false);
            if(disposed){renewed.Dispose();throw new ObjectDisposedException("CoolingPipe");}
            access=bridge=renewed;
            frame=await bridge.Exchange(request).ConfigureAwait(false);
        }
        if(request.Op=="read" && Stopwatch.GetTimestamp()-localStamp>3*Stopwatch.Frequency)
        {
            try {await Local(new CoolingCommand()).ConfigureAwait(false);}
            catch(IOException){CloseWorker();}
            catch(TimeoutException){CloseWorker();}
        }
        if(localFrame!=null)
        {
            if(!frame.Fans.Any(f=>f.BoardChannel))
                frame.Fans.AddRange(localFrame.Fans.Where(f=>f.Mode=="read"&&f.RpmSource=="LHM"));
            frame.Meters.AddRange(localFrame.Meters.Where(m=>!frame.Meters.Any(p=>p.Id==m.Id)));
            if(frame.Board==null)frame.Board=localFrame.Board;
        }
        if(!frame.Managed && !request.BoardTelemetry){bridge.Dispose();access=null;}
        return frame;
    }
    private async Task<ThermalFrame> Local(CoolingCommand request)
    {
        if(disposed)throw new ObjectDisposedException("CoolingPipe");
        if(worker!=null && worker.HasExited) {worker.Dispose();worker=null;}
        if(worker==null)
        {
            worker=Process.Start(new ProcessStartInfo(LocalState.Executable,"--cooling-worker")
            {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
                WindowStyle=ProcessWindowStyle.Hidden
            });
        }
        var process=worker;
        await process.StandardInput.WriteLineAsync(Convert.ToBase64String(BenchJson.Bytes(request))).ConfigureAwait(false);
        var line=process.StandardOutput.ReadLineAsync();
        if(await Task.WhenAny(line,Task.Delay(3200)).ConfigureAwait(false)!=line)throw new TimeoutException();
        string response=await line.ConfigureAwait(false);
        if(response==null || response.Length>192*1024)throw new EndOfStreamException();
        localFrame=BenchJson.Read<ThermalFrame>(Convert.FromBase64String(response));
        localStamp=Stopwatch.GetTimestamp();
        return localFrame;
    }
    private void CloseWorker()
    {
        if(worker==null)return;
        // Do not kill the process, so it can restore any channels it owns.
        try {worker.StandardInput.Close();} catch(InvalidOperationException) { } catch(IOException) { }
        worker.Dispose();worker=null;
    }
    public void Dispose()
    {
        disposed=true;
        if(access!=null){access.Dispose();access=null;}
        CloseWorker();
    }
}
