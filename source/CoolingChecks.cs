// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;

internal static class CoolingChecks
{
    private static ThermalFrame Frame(int? temperature=50,int? speed=1120,string mode="auto",int? target=null, string id="main")
    {
        var frame=new ThermalFrame();
        frame.Fans.Add(new FanReading {Id=id,Name=id,Adjustable=true,Rpm=speed,Min=30,Max=100,Temperature=temperature,Mode=mode,Target=target});
        return frame;
    }
    internal static void Run()
    {
        var writes=new List<int>();
        bool resetDenied=false;
        long time=0;
        var control=new CoolingGovernor((id,p)=>{writes.Add(p);return p>=0 || !resetDenied;},()=>time);
        var curve=new CoolingCommand{Op="curve",Fan="main",Low=45,Middle=70};
        var read=new CoolingCommand();
        var first=Frame();
        control.Sample(first,curve);
        BenchChecks.Assert(first.Applied&&first.Managed&&writes.SequenceEqual(new[]{53}),"curve interpolation");
        control.Sample(Frame(75,1200,"external",53),read);
        BenchChecks.Assert(writes.Last()==100,"high temperature commands full speed");
        resetDenied=true;
        var hot=Frame(82,2400,"external",100);
        control.Sample(hot,read);
        BenchChecks.Assert(control.Active&&hot.Fans[0].Mode=="restoring"&&writes.Last()==-1,"failed reset stays owned for retry");
        resetDenied=false;
        control.Sample(Frame(83,2400,"external",100),read);
        BenchChecks.Assert(!control.Active&&writes.Last()==-1,"hot controller restored");
        control.Sample(Frame(50,0,"external"),curve);
        BenchChecks.Assert(!control.Active&&writes.Last()==-1,"external ownership never taken over");
        control.Sample(Frame(50,0),curve);
        for(int i=0;i<10;i++)
        {
            time+=450;
            control.Sample(Frame(50,0,"external",53),read);
        }
        BenchChecks.Assert(control.Active,"fast sampling gives the fan time to spin up");
        time+=450;
        control.Sample(Frame(50,0,"external",53),read);
        BenchChecks.Assert(!control.Active&&writes.Last()==-1,"stalled rotor falls back to auto");
        control.Sample(Frame(),curve);
        control.Sample(Frame(null,null,"external"),read);
        BenchChecks.Assert(!control.Active&&writes.Last()==-1,"missing sensor falls back to auto");
        control.Sample(Frame(),curve);
        control.Sample(Frame(50,1100,"external",74),read);
        BenchChecks.Assert(!control.Active&&writes.Last()==53,"external setpoint wins");
        control.Sample(Frame(),curve);
        BenchChecks.Assert(control.Restore()&&!control.Active&&writes.Last()==-1,"shutdown restores the channel");
        var invalid=Frame();
        control.Sample(invalid,new CoolingCommand{Op="curve",Fan="main",Low=0,Middle=50});
        BenchChecks.Assert(!invalid.Applied&&!control.Active,"unsafe setpoint rejected");
        BenchChecks.Pass("GPU curve interpolation, ownership, thermal limit, stalled fan, missing sensor and return to automatic control");
        TestPulseAndPresets();
        PreviewMotion();
        TestMeasuredChannels();
        TestManualControl();
        TestCoolingAccessPipe();
        TestBoardProfiles();
    }

    private static void TestBoardProfiles()
    {
        const string asus="ASUSTeK COMPUTER INC.";
        var prime=BoardCoolingProfile.Find(asus,"PRIME Z790-A WIFI");
        var rog=BoardCoolingProfile.Find(asus,"ROG STRIX Z790-E GAMING WIFI II");
        var b650=BoardCoolingProfile.Find(asus,"PRIME B650-PLUS");
        BenchChecks.Assert(prime!=null && prime.Matches("/lpc/nct6798d/0") && !prime.Matches("/lpc/nct6799d/0") &&
            prime.Role(0)=="Intake" && prime.Role(1)=="Radiator" && prime.Role(5)=="Pump" && prime.Role(6)==null,
            "ASUS PRIME uses exact board, chip and RPM/PWM index pairs");
        BenchChecks.Assert(rog.Matches("/lpc/nct6798d/0") && rog.Role(6)=="Pump" && rog.Role(5)=="Intake" &&
            b650.Matches("/lpc/nct6799d/0") && b650.Role(5)=="Pump" && b650.Role(4)==null &&
            BoardCoolingProfile.Find(asus,"PRIME Z790-P")==null && BoardCoolingProfile.Find("other","PRIME Z790-A WIFI")==null,
            "other supported boards have separate verified layouts and unknown variants are not writable");
        var writes=new List<int>();
        var control=new CoolingGovernor((id,duty)=>{writes.Add(duty);return true;});
        var pump=Frame(speed:3400);
        pump.Fans[0].Pump=true;pump.Fans[0].Min=100;
        control.Sample(pump,new CoolingCommand{Op="manual",Fan="main",Duty=80});
        BenchChecks.Assert(!pump.Applied && writes.Count==0,"the pump refuses an unverified reduced duty");
        control.Sample(pump,new CoolingCommand{Op="manual",Fan="main",Duty=100});
        BenchChecks.Assert(pump.Applied && writes.SequenceEqual(new[]{100}),"100 percent pump mode is allowed");
        BenchChecks.Pass("board and chip profile matching, independent ASUS layouts and full-speed pump protection");
    }

    private static void TestManualControl()
    {
        var writes=new List<string>();
        bool reject=false;
        var governor=new CoolingGovernor((id,duty)=>{writes.Add(id+":"+duty);return !(reject&&id=="side"&&duty>=0);});
        var command=new CoolingCommand{Fan="main",Op="manual",Duty=57,Together=true};
        Func<int,int?,string,ThermalFrame> sample=(temp,target,mode)=>
        {
            var result=Frame(temp,830,mode,target);
            result.Fans.Add(Frame(temp,930,mode,target,"side").Fans[0]);
            foreach(var f in result.Fans){f.DeviceId="gpu0";f.ChannelCount=2;}
            result.Fans.Add(Frame(temp,530,"auto",null,"different").Fans[0]);
            return result;
        };
        var first=sample(50,null,"auto");
        governor.Sample(first,command);
        BenchChecks.Assert(first.Applied && writes.SequenceEqual(new[]{"main:57","side:57"}) &&
            first.Fans[0].Rpm==830 && first.Fans[1].Mode=="manual","linked speed is scoped to the same physical device and keeps measured RPM");
        governor.Sample(sample(75,57,"external"),new CoolingCommand());
        BenchChecks.Assert(writes.Skip(2).SequenceEqual(new[]{"main:100","side:100"}),"manual control reaches full speed at the thermal limit");
        governor.Sample(sample(70,100,"external"),new CoolingCommand{Op="auto",Fan="main",Together=true});
        BenchChecks.Assert(!governor.Active && writes.Count(x=>x.EndsWith(":-1"))==2,"linked auto releases both channels");
        reject=true;
        var refused=sample(50,null,"auto");governor.Sample(refused,command);
        BenchChecks.Assert(!refused.Applied && !governor.Active && writes.Last()=="main:-1","a partially rejected group returns owned channels to Auto");
        command.Duty=20;
        int before=writes.Count;
        governor.Sample(sample(50,null,"auto"),command);
        BenchChecks.Assert(writes.Count==before,"a group cannot bypass the manual minimum");
        BenchChecks.Pass("manual duty, live RPM, device-scoped linking, failed-write rollback and linked Auto");
    }

    private static void TestCoolingAccessPipe()
    {
        string name="Blackout.Cooling.Proof."+Guid.NewGuid().ToString("N");
        var security=new PipeSecurity();
        var user=CoolingAccess.User();
        security.AddAccessRule(new PipeAccessRule(user,PipeAccessRights.FullControl,AccessControlType.Allow));
        using(var server=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,512,512,security))
        using(var client=new NamedPipeClientStream(".",name,CoolingAccessProtocol.ClientRights,PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification,HandleInheritability.None))
        {
            var wait=Task.Run(()=>CoolingAccessProtocol.WaitForClient(server,1200));
            client.Connect(1200);
            BenchChecks.Assert(wait.Wait(1600)&&wait.Result,"cooling access pipe completes its Windows handshake");
            client.WriteByte(CoolingAccessProtocol.Hello);
            BenchChecks.Assert(server.ReadByte()==CoolingAccessProtocol.Hello,"cooling access identification header");
            bool verified=false;
            server.RunAsClient(()=>{using(var peer=WindowsIdentity.GetCurrent())verified=user.Equals(peer.User);});
            BenchChecks.Assert(verified,"the host can identify the caller without borrowing elevated rights");
            var request=new CoolingCommand{Op="manual",Fan="Graphics/0",Duty=60,Together=true};
            CoolingAccessProtocol.Send(client,request,CoolingAccessProtocol.CommandLimit).GetAwaiter().GetResult();
            var received=CoolingAccessProtocol.Receive<CoolingCommand>(server,CoolingAccessProtocol.CommandLimit).GetAwaiter().GetResult();
            var simulation=new CoolingSimulation();
            var sample=simulation.Sample(received);
            sample.ThroughAccess=true;
            var sending=CoolingAccessProtocol.Send(server,sample,CoolingAccessProtocol.FrameLimit);
            var ack=CoolingAccessProtocol.Receive<ThermalFrame>(client,CoolingAccessProtocol.FrameLimit).GetAwaiter().GetResult();
            sending.GetAwaiter().GetResult();
            BenchChecks.Assert(received.Allowed&&ack.ThroughAccess&&ack.Applied&&ack.Fans.Count(f=>f.Mode=="manual")==2,"both channels acknowledge a framed manual write in the simulator");
            byte[] invalid=BitConverter.GetBytes(CoolingAccessProtocol.CommandLimit+1);
            client.Write(invalid,0,invalid.Length);
            bool refused=false;
            try {CoolingAccessProtocol.Receive<CoolingCommand>(server,CoolingAccessProtocol.CommandLimit).GetAwaiter().GetResult();}
            catch(InvalidDataException){refused=true;}
            BenchChecks.Assert(refused&&!new CoolingCommand{Op="exec",Fan="Graphics/0"}.Allowed,"oversized and unrecognized commands are rejected");
        }
        BenchChecks.Pass("cooling access framing, caller identity and bounded command set without elevation");
    }

    private static void TestPulseAndPresets()
    {
        long time=0;var writes=new List<int>();
        var control=new CoolingGovernor((id,value)=>{writes.Add(value);return true;},()=>time);
        var test=new CoolingCommand{Fan="main",Op="test"};
        var mode=new CoolingCommand{Fan="main",Op="curve",Preset="quiet"};
        var cancel=new CoolingCommand{Fan="main",Op="end-test"};
        var read=new CoolingCommand();
        var started=Frame();
        control.Sample(started,test);
        BenchChecks.Assert(started.Fans[0].TestMilliseconds==8000 && started.Fans[0].Rpm==1120 &&
            started.Fans[0].Target==75 && writes.SequenceEqual(new[]{75}),"test reports an independent setpoint and measured RPM");
        time=2000;control.Sample(Frame(50,1420,"external",75),test);
        BenchChecks.Assert(control.UntilNextTestEnd==6000 && writes.Count==1,"repeated start cannot extend the hardware test");
        time=8000;var expired=Frame(50,1420,"external",75);
        control.Sample(expired,read);
        BenchChecks.Assert(!control.Active && writes.Last()==-1 && expired.Fans[0].Mode=="auto","eight-second test restores firmware Auto");
        control.Sample(Frame(),mode);
        BenchChecks.Assert(writes.Last()==50,"quiet preset uses a temperature curve");
        control.Sample(Frame(50,1200,"external",50),test);
        var cancelled=Frame(50,1410,"external",75);
        control.Sample(cancelled,cancel);
        BenchChecks.Assert(cancelled.Fans[0].Preset=="quiet" && cancelled.Fans[0].Mode=="curve" && writes.Last()==50,
            "ending a test restores the previously selected curve");
        control.Sample(Frame(50,1140,"external",50),test);
        var tooHot=Frame(82,1480,"external",75);
        control.Sample(tooHot,read);
        BenchChecks.Assert(!control.Active&&writes.Last()==-1,"a test yields to firmware immediately at the thermal limit");
        var someoneElse=Frame(54,1200,"external",68);
        control.Sample(someoneElse,test);
        BenchChecks.Assert(!someoneElse.Applied && !control.Active,"never test a channel controlled by another app");
        BenchChecks.Pass("guarded eight-second fan test, cancel, restart deadline and preset restoration");
    }

    private static void PreviewMotion()
    {
        var rotor=new RotorMotion();
        rotor.Begin();rotor.Drag(40,.05);
        BenchChecks.Assert(rotor.Angle==40 && rotor.Rpm==0,"model blades follow a direct drag independent of measured speed");
        rotor.Tick(0,.08);
        BenchChecks.Assert(rotor.Angle==40,"measured animation cannot override a held blade");
        rotor.End(true,0);rotor.Tick(0,.1);
        BenchChecks.Assert(rotor.Angle>40,"manual spin coasts on release");
        rotor.Preview(true);
        for(int i=0;i<15;i++)rotor.Tick(0,.1);
        BenchChecks.Assert(rotor.InDemo && rotor.Blur>.5 && rotor.Rpm==0,"visual test never replaces the measured RPM");
        for(int i=0;i<100;i++)rotor.Tick(0,.1);
        BenchChecks.Assert(!rotor.InDemo && !rotor.Active && rotor.Rpm==0,"visual test decays to a measured stop");
        var live=new RotorMotion();
        live.Tick(1500,.025);
        BenchChecks.Assert(live.Rpm==1500 && Math.Abs(live.Angle-225)<.00001,"1500 RPM advances exactly 225 degrees over 25 ms");
        BenchChecks.Assert(live.Blur>.99,"motion blur covers the swept angle above the display refresh rate");
        var betweenFrames=new RotorMotion();
        betweenFrames.Tick(480,.002,.05);
        BenchChecks.Assert(Math.Abs(betweenFrames.Angle-5.76)<.00001 && betweenFrames.Blur>.99,
            "an intermediate poll uses the frame exposure without advancing the shaft twice");
        live.Tick(1500,.150);
        var highRefresh=new RotorMotion();
        for(int i=0;i<35;i++)highRefresh.Tick(1500,.005);
        BenchChecks.Assert(Math.Abs(live.Angle-highRefresh.Angle)<.00001,"the shaft keeps time at different frame rates and across skipped frames");
        double stopped=live.Angle;
        live.Tick(0,.025);
        BenchChecks.Assert(live.Rpm==0 && live.Angle==stopped && live.Blur==0&&!live.Active,"an observed stop freezes the rotor without synthetic coasting");
        var aligned=new RotorMotion();
        aligned.Tick(1800,1d/30);
        double alignedPhase=aligned.VisibleAngle;
        aligned.Tick(1800,1d/30);
        BenchChecks.Assert(Math.Abs(aligned.Angle)<.00001 && Math.Abs(aligned.VisibleAngle-alignedPhase)>1,
            "shutter samples keep a full-turn alias visibly moving without changing the calculated shaft speed");
        BenchChecks.Pass("live RPM phase integration, anti-aliasing, zero-speed stop and isolated manual spin");
    }

    private static void TestMeasuredChannels()
    {
        var sample=new int?[2];
        var a=new NvidiaTachometers.Cooler{Index=1,Rpm=640};
        var b=new NvidiaTachometers.Cooler{Index=2,Rpm=1230};
        BenchChecks.Assert(NvidiaTachometers.MapCoolers(new[]{b,a},sample)&&sample.SequenceEqual(new int?[]{640,1230}),"tachometers match channel IDs when discovery order changes");
        a.Index=0;b.Index=1;b.Rpm=0;
        BenchChecks.Assert(NvidiaTachometers.MapCoolers(new[]{b,a},sample)&&sample.SequenceEqual(new int?[]{640,0}),"zero-based channels retain a measured zero");
        b.Index=0;
        BenchChecks.Assert(!NvidiaTachometers.MapCoolers(new[]{b,a},new int?[2]),"duplicate IDs never masquerade as two sensors");
        long tick=System.Diagnostics.Stopwatch.Frequency;
        var fan=new FanReading{DriverRpm=1600,SampledAt=tick,RpmSource="NVAPI"};
        BenchChecks.Assert(!fan.Fresh(tick),"the requested speed is never used as measured RPM");
        fan.Rpm=0;
        BenchChecks.Assert(fan.Fresh(tick) && !fan.Fresh(tick*4),"fresh zero RPM is distinguishable from a stale tachometer");
        var model=new RigMesh(0);
        var fan0=new FanPart(FanBank.Graphics,0);
        var fan1=new FanPart(FanBank.Graphics,1);
        var banks=new FanReading[4][];
        banks[(int)FanBank.Graphics]=new[]{
            new FanReading{Rpm=1500,SampledAt=tick,RpmSource="NVAPI"},fan};
        double oldAngle=model.FanAngle(fan1);
        model.TurnFans(banks,.025,tick);
        BenchChecks.Assert(Math.Abs(model.FanAngle(fan0)-225)<.00001 && model.FanAngle(fan1)==oldAngle,"only the measured spinning channel moves on the 3D model");
        BenchChecks.Assert(!model.TurnFans(banks,.10,tick*4) && model.FanAngle(fan0)==225,"the 3D model stops when its data expires");
        BenchChecks.Pass("independent NVAPI cooler IDs, correct channel on the 3D model, measured zero and stale signal");
    }
}
