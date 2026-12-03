// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.AccessControl;
using System.Threading;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

internal sealed class BoardCoolingProfile
{
    private readonly string chip;
    private readonly int[] chassis;
    private readonly int cpu,pump;
    internal readonly string Product;
    private BoardCoolingProfile(string product,string chip,int cpu,int pump,params int[] chassis)
    {
        Product=product;this.chip=chip;this.cpu=cpu;this.pump=pump;this.chassis=chassis;
    }
    internal static BoardCoolingProfile Find(string maker,string product)
    {
        if(!String.Equals(maker,"ASUSTeK COMPUTER INC.",StringComparison.OrdinalIgnoreCase))return null;
        switch((product??"").Trim().ToUpperInvariant())
        {
            case "PRIME Z790-A WIFI":return new BoardCoolingProfile("PRIME Z790-A WIFI","nct6798d",1,5,0);
            case "ROG STRIX Z790-E GAMING WIFI II":return new BoardCoolingProfile("ROG STRIX Z790-E GAMING WIFI II","nct6798d",1,6,0,2,3,4,5);
            case "PRIME B650-PLUS":return new BoardCoolingProfile("PRIME B650-PLUS","nct6799d",1,5,0,2,3);
            default:return null;
        }
    }
    internal static BoardCoolingProfile Current()
    {
        using(var key=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
            return key==null?null:Find(key.GetValue("BaseBoardManufacturer") as string,key.GetValue("BaseBoardProduct") as string);
    }
    internal bool Matches(string id)
    {
        return id!=null && id.StartsWith("/lpc/"+chip+"/",StringComparison.OrdinalIgnoreCase);
    }
    internal string Role(int index)
    {
        if(index==pump)return "Pump";
        if(index==cpu)return "Radiator";
        return chassis.Contains(index)?"Intake":null;
    }
}

internal sealed class BoardCooling:IDisposable
{
    internal const string Source="Super I/O";
    private const string BusLock=@"Global\Access_ISABUS.HTP.Method";
    private readonly BoardCoolingProfile profile;
    private Computer computer;
    private IHardware superIo;
    private Mutex bus;
    private bool started;
    private long lastRead;
    private ThermalFrame latest;
    private readonly Dictionary<string,Channel> channels=new Dictionary<string,Channel>();
    private sealed class Channel
    {
        internal ISensor Pwm;
        internal string Role;
        internal FanReading Reading;
        internal int? Command;
        internal long Sent;
        internal bool Confirmed;
    }
    internal BoardCooling(BoardCoolingProfile profile){this.profile=profile;}
    internal static bool IsBoardId(string id){return id!=null && id.StartsWith("board/",StringComparison.Ordinal);}
    internal bool Holding {get{return channels.Values.Any(c=>c.Command.HasValue);}}

    private void Open()
    {
        started=true;
        computer=new Computer{IsMotherboardEnabled=true,IsCpuEnabled=true};
        computer.Open();
        var available=computer.Hardware.Where(h=>h.HardwareType==HardwareType.Motherboard)
            .SelectMany(h=>h.SubHardware).Where(h=>h.HardwareType==HardwareType.SuperIO&&profile.Matches(h.Identifier.ToString())).ToArray();
        if(available.Length==1)superIo=available[0];
        bus=Mutex.OpenExisting(BusLock,MutexRights.Synchronize|MutexRights.Modify);
    }
    private bool Lock()
    {
        if(bus==null)return false;
        try{return bus.WaitOne(35);}
        catch(AbandonedMutexException){return true;}
    }

    internal void Read(ThermalFrame target,bool force=false)
    {
        if(profile==null)return;
        target.Board=profile.Product;
        long now=Stopwatch.GetTimestamp();
        try
        {
            if(!started)Open();
            if(superIo==null || bus==null)
            {
                target.BoardStatus="Контроллер платы недоступен";
                return;
            }
            if(force || latest==null || now-lastRead>=Stopwatch.Frequency*3/10)
            {
                lastRead=now;
                latest=Lock()?ReadLocked():null;
            }
        }
        catch(Exception e)
        {
            if(e is OutOfMemoryException || e is StackOverflowException)throw;
            latest=null;
        }
        if(latest==null)
        {
            target.BoardStatus="Опрос платы временно недоступен";
            return;
        }
        foreach(var fan in latest.Fans)target.Fans.Add(fan.Copy());
        target.Meters.AddRange(latest.Meters);
    }

    private ThermalFrame ReadLocked()
    {
        try
        {
            var result=new ThermalFrame();
            int? temperature=null;
            foreach(var h in computer.Hardware.Where(c=>c.HardwareType==HardwareType.Cpu))
            {
                h.Update();
                var packages=h.Sensors.Where(s=>s.SensorType==SensorType.Temperature && s.Value>0 && s.Value<125 &&
                    (s.Name.EndsWith("Package",StringComparison.OrdinalIgnoreCase) ||
                     s.Name.IndexOf("Tctl",StringComparison.OrdinalIgnoreCase)>=0))
                    .Select(s=>(int)Math.Round(s.Value.Value)).ToArray();
                if(packages.Length>0)temperature=Math.Max(temperature.GetValueOrDefault(),packages.Max());
            }
            if(temperature.HasValue)result.Meter("board/cpu/temp","Температура CPU","°C",temperature.Value);
            superIo.Update();
            long stamp=Stopwatch.GetTimestamp();
            var all=superIo.Sensors;
            foreach(var tach in all.Where(s=>s.SensorType==SensorType.Fan && s.Value>=0 && s.Value<60000))
            {
                var pairs=all.Where(s=>s.SensorType==SensorType.Control && s.Index==tach.Index && s.Control!=null).ToArray();
                var pwm=pairs.Length==1?pairs[0]:null;
                int? speed=RoundPercent(pwm);
                string id="board/"+profile.Product+tach.Identifier;
                Channel channel;
                if(!channels.TryGetValue(id,out channel))channels[id]=channel=new Channel();
                channel.Role=profile.Role(tach.Index);channel.Pwm=pwm;
                bool pump=channel.Role=="Pump";
                var reading=new FanReading
                {
                    Id=id,Device=profile.Product,DeviceId=channel.Role==null?null:"board/"+profile.Product+(pump?"/pump":"/fans"),
                    Name=pump?"Помпа":"Fan "+(tach.Index+1)+" · ASUS",
                    Group=pump?null:channel.Role,Mode=channel.Command.HasValue?"external":"auto",Rpm=(int)Math.Round(tach.Value.Value),
                    Duty=speed,Temperature=temperature,RpmSource=Source,SampledAt=stamp,
                    Min=pump?100:CoolingGovernor.MinimumDuty,Max=100,Pump=pump,BoardChannel=true
                };
                reading.Adjustable=channel.Role!=null && pwm!=null && speed.HasValue && temperature.HasValue && reading.Rpm>=150 &&
                    (pwm.Control.ControlMode!=ControlMode.Software || channel.Command.HasValue);
                if(channel.Command.HasValue)
                {
                    int expected=channel.Command.Value;
                    bool matches=speed.HasValue && Math.Abs(speed.Value-expected)<=3;
                    reading.Target=expected;
                    if(matches)channel.Confirmed=true;
                    else if(stamp-channel.Sent>Stopwatch.Frequency*3/2)
                    {
                        if(channel.Confirmed && speed.HasValue)
                        {
                            reading.Target=speed;
                            channel.Command=null;
                        }
                        else
                        {
                            reading.Adjustable=false;
                            reading.ControlProblem="Плата не подтвердила скорость";
                        }
                    }
                }
                channel.Reading=reading;
                result.Fans.Add(reading);
            }
            foreach(var device in result.Fans.GroupBy(f=>f.DeviceId))
            {
                int active=device.Count(f=>f.Adjustable);
                foreach(var fan in device)fan.ChannelCount=active;
            }
            return result;
        }
        finally {bus.ReleaseMutex();}
    }

    private static int? RoundPercent(ISensor pwm)
    {
        return pwm!=null && pwm.Value>=0 && pwm.Value<=100?(int?)Math.Round(pwm.Value.Value):null;
    }

    internal bool Set(string id,int duty)
    {
        Channel channel;
        if(!channels.TryGetValue(id,out channel) || channel.Pwm==null || channel.Pwm.Control==null)return false;
        if(duty>=0)
        {
            var last=channel.Reading;
            if(last==null || !last.Adjustable || !last.Temperature.HasValue || last.Temperature>=CoolingGovernor.ReturnToAuto ||
                !last.Fresh(Stopwatch.GetTimestamp()) || duty<last.Min || duty>last.Max)return false;
        }
        else if(!channel.Command.HasValue)return true;
        if(!Lock())return false;
        try
        {
            if(duty<0)
            {
                channel.Pwm.Control.SetDefault();
                channel.Command=null;
            }
            else
            {
                int? previous=channel.Command;
                channel.Pwm.Control.SetSoftware(duty);
                channel.Command=duty;channel.Sent=Stopwatch.GetTimestamp();
                channel.Confirmed=previous==duty&&channel.Confirmed;
            }
            latest=null;
            return true;
        }
        catch(Exception e)
        {
            if(e is OutOfMemoryException || e is StackOverflowException)throw;
            return false;
        }
        finally {bus.ReleaseMutex();}
    }

    public void Dispose()
    {
        foreach(var entry in channels.Where(p=>p.Value.Command.HasValue).ToArray())Set(entry.Key,-1);
        if(bus!=null){bus.Dispose();bus=null;}
    }
}
