// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

[DataContract]
internal sealed class ModeCaps
{
    [DataMember]
    public string Id;
    [DataMember(EmitDefaultValue = false)]
    public string Name;
    [DataMember]
    public bool Color, Brightness, Speed, Direction;
    [DataMember]
    public int LevelStep = 1, SpeedSteps = 1;
}

[DataContract]
internal sealed class ZoneCaps
{
    [DataMember]
    public string Id, Name, Role, Format = "RGB";
    [DataMember]
    public int LedCount;
    [DataMember]
    public bool Individual, SoftwareUpdates, HardwareEffects;
    [DataMember]
    public List<ModeCaps> Modes = new List<ModeCaps>();
    internal ModeCaps Mode(string id)
    {
        return Modes.FirstOrDefault(m => m.Id == id);
    }

    internal void Validate()
    {
        if (!BenchJson.Identifier(Id) || String.IsNullOrWhiteSpace(Name) || Name.Length > 160 || (Format != "RGB" && Format != "RGBW" && Format != "Display") || LedCount < 0 || LedCount > 8192 || (Individual && LedCount == 0) || Modes == null || Modes.Count > 96 || Modes.Any(m => m == null || !BenchJson.Identifier(m.Id) || m.LevelStep < 1 || m.LevelStep > 100 || m.SpeedSteps < 1 || m.SpeedSteps > 100) || Modes.Select(m => m.Id).Distinct().Count() != Modes.Count)
            throw new InvalidDataException(Ui.T("Некорректные возможности зоны."));
    }
}

[DataContract]
internal sealed class BenchDevice
{
    [DataMember]
    public string Id, Name, Adapter, Health = "ready", Detail, HardwareKey;
    [DataMember(EmitDefaultValue = false)]
    public bool RequiresMemoryAccess;
    internal string DisplayName { get { return Adapter == "native" || Adapter == "sim" ? Ui.Stock(Name) : Name; } }
    internal string DisplayZone(ZoneCaps zone) { return Adapter == "native" || Adapter == "sim" ? Ui.Stock(zone.Name) : zone.Name; }
    internal string DisplayDetail { get { return Adapter == "native" || Adapter == "sim" ? Ui.Diagnostic(Detail) : Detail; } }
    [DataMember]
    public List<ZoneCaps> Zones = new List<ZoneCaps>();
    internal string Key
    {
        get
        {
            return Adapter + "/" + Id;
        }
    }

    internal bool Ready
    {
        get
        {
            return Health == "ready";
        }
    }

    internal void Validate(bool discovery = false)
    {
        if (discovery && Zones == null)
            Zones = new List<ZoneCaps>();
        if (!BenchJson.Identifier(Id) || !BenchJson.Identifier(Adapter) || String.IsNullOrWhiteSpace(Name) || Name.Length > 180 || Zones == null || Zones.Count > 256 || Zones.Select(z => z.Id).Distinct().Count() != Zones.Count || !new[]
        {
            "ready",
            "busy",
            "unknown",
            "offline",
            "error"
        }.Contains(Health) || (Ready && ((!discovery && Zones.Count == 0) || Zones.Any(z => z == null || z.Modes == null || z.Modes.Count == 0))))
            throw new InvalidDataException(Ui.T("Некорректное описание устройства."));
        foreach (var zone in Zones)
            zone.Validate();
    }
}

[DataContract]
internal sealed class PixelValue
{
    [DataMember]
    public int Index, Rgb, White;
    internal PixelValue Copy()
    {
        return (PixelValue)MemberwiseClone();
    }
}

[DataContract]
internal sealed class BenchValue
{
    [DataMember]
    public string Mode = "Solid";
    [DataMember]
    public int Rgb = 0xBDD7D6, White, Level = 80, Speed = 2, Rotation;
    [DataMember]
    public bool Reverse;
    [DataMember(EmitDefaultValue = false)]
    public List<PixelValue> Pixels;
    internal BenchValue Copy()
    {
        var v = (BenchValue)MemberwiseClone();
        v.Pixels = Pixels == null ? null : Pixels.Select(p => p.Copy()).ToList();
        return v;
    }

    internal static int SnapLevel(double value,int step)
    {
        return Math.Max(0,Math.Min(100/step,(int)Math.Round(value/step,MidpointRounding.AwayFromZero)))*step;
    }

    internal bool SameOutput(BenchValue other, ZoneCaps zone, string image, string otherImage)
    {
        if (other == null || Mode != other.Mode) return false;
        if (Mode == "Off") return true;
        var m = zone.Mode(Mode);
        if (m == null || (m.Color && (Rgb != other.Rgb || White != other.White))
            || (m.Brightness && Level != other.Level) || (m.Speed && Speed != other.Speed)
            || (m.Direction && Reverse != other.Reverse)
            || (Mode == "Picture" && (Rotation != other.Rotation || image != otherImage))) return false;
        int count = Pixels == null ? 0 : Pixels.Count;
        if (count != (other.Pixels == null ? 0 : other.Pixels.Count)) return false;
        if (count == 0) return true;
        var right = other.Pixels.ToDictionary(px => px.Index);
        return Pixels.All(px => { PixelValue q; return right.TryGetValue(px.Index, out q) && px.Rgb == q.Rgb && px.White == q.White; });
    }

    internal void Validate()
    {
        if (!BenchJson.Identifier(Mode) || Rgb < 0 || Rgb > 0xFFFFFF || White < 0 || White > 255 || Level < 0 || Level > 100 || Speed < 1 || Speed > 100 || Rotation < 0 || Rotation > 3 || (Pixels != null && (Pixels.Count > 8192 || Pixels.Any(p => p == null || p.Index < 0 || p.Index >= 8192 || p.Rgb < 0 || p.Rgb > 0xFFFFFF || p.White < 0 || p.White > 255) || Pixels.Select(p => p.Index).Distinct().Count() != Pixels.Count)))
            throw new InvalidDataException(Ui.T("Некорректные параметры света."));
    }

    internal string Incompatible(ZoneCaps caps)
    {
        ModeCaps m = caps.Mode(Mode);
        if (m == null)
            return Ui.T("нет режима «") + BenchNames.Mode(Mode) + "»";
        if (White > 0 && caps.Format != "RGBW")
            return Ui.T("нет белого канала");
        if (Rotation != 0 && caps.Format != "Display")
            return Ui.T("здесь нет поворота изображения");
        if (Pixels != null && Pixels.Count > 0 && (Mode != "Solid" || !m.Color || !caps.Individual || Pixels.Any(p => p.Index >= caps.LedCount || (p.White > 0 && caps.Format != "RGBW"))))
            return Ui.T("другая адресация LED");
        if (m.Speed && Speed > m.SpeedSteps)
            return Ui.T("скорость выходит за диапазон");
        if (m.Brightness && m.LevelStep > 1 && Level % m.LevelStep != 0)
            return Ui.T("другой шаг яркости");
        if (Reverse && !m.Direction)
            return Ui.T("нет обратного направления");
        if (Speed > 1 && !m.Speed && Mode != "Off")
            return Ui.T("нет регулировки скорости");
        // A saved brightness different from full output cannot be reproduced on a fixed-brightness lamp.
        if (!m.Brightness && Mode != "Off" && Level != 100)
            return Ui.T("фиксированная яркость");
        return null;
    }

    internal void Fit(ZoneCaps caps)
    {
        var m = caps.Mode(Mode) ?? caps.Mode("Solid") ?? caps.Modes.First();
        Mode = m.Id;
        Level = m.Brightness ? SnapLevel(Level,m.LevelStep) : 100;
        Speed = m.Speed ? Math.Max(1, Math.Min(m.SpeedSteps, Speed)) : 1;
        Reverse = m.Direction && Reverse;
        if (caps.Format != "RGBW")
            White = 0;
        if (!caps.Individual || Mode != "Solid")
            Pixels = null;
    }

    internal LightStyle Native()
    {
        LightMode mode;
        if (!Enum.TryParse(Mode, out mode))
            throw new InvalidDataException(Ui.T("Неизвестный аппаратный эффект."));
        return new LightStyle
        {
            Mode = Level == 0 ? LightMode.Off : mode,
            Rgb = Rgb,
            Level = Math.Max(1, Level),
            Speed = Speed,
            Reverse = Reverse,
            Rotation = Rotation
        };
    }

    internal static BenchValue From(LightStyle s)
    {
        return new BenchValue
        {
            Mode = s.Mode.ToString(),
            Rgb = s.Rgb,
            Level = s.Level,
            Speed = s.Speed,
            Reverse = s.Reverse,
            Rotation = s.Rotation
        };
    }
}

[DataContract]
internal sealed class BenchLink
{
    internal string DisplayLabel { get { return Source != null && (Source.StartsWith("native/",StringComparison.Ordinal) || Source.StartsWith("sim/",StringComparison.Ordinal)) ? Ui.Stock(Label) : Label; } }
    [DataMember]
    public string Source, Zone, Label, Role;
    [DataMember(EmitDefaultValue = false)]
    public string Binding;
    [DataMember(EmitDefaultValue = false)]
    public ZoneCaps Capabilities;
    [DataMember]
    public BenchValue Value;
    internal string Key
    {
        get
        {
            return Source + "/" + Zone;
        }
    }

    internal BenchLink Copy()
    {
        var b = (BenchLink)MemberwiseClone();
        b.Value = Value.Copy();
        return b;
    }
}

[DataContract]
internal sealed class BenchProfile
{
    [DataMember(Name = "benchVersion", IsRequired = true)]
    public int Version = 2;
    [DataMember]
    public string Name;
    [DataMember(Name="stockName", EmitDefaultValue=false)]
    public string StockName;
    internal string DisplayName { get { return StockName == Name && StudioScene.PresetNames.Contains(Name) ? Ui.T(Name) : Name; } }
    [DataMember]
    public List<BenchLink> Lights = new List<BenchLink>();
    [DataMember]
    public List<string> Route = new List<string>();
    [DataMember(EmitDefaultValue = false)]
    private List<string> skipped;
    internal List<string> Ignored
    {
        get
        {
            return skipped ?? (skipped = new List<string>());
        }
    }

    [DataMember(EmitDefaultValue = false)]
    public string Image;
    internal BenchProfile Copy()
    {
        return new BenchProfile
        {
            Name = Name,
            StockName = StockName,
            Image = Image,
            Lights = Lights.Select(l => l.Copy()).ToList(),
            Route = new List<string>(Route),
            skipped = new List<string>(Ignored)
        };
    }

    internal BenchLink Get(string key)
    {
        return Lights.FirstOrDefault(l => l.Key == key);
    }

    internal void Validate()
    {
        if (Version != 2 || String.IsNullOrWhiteSpace(Name) || Name.Length > 100 || Name.Any(Char.IsControl) || Lights == null || Lights.Count > 512 || Route == null || Route.Count > 512 || Lights.Any(l => l == null || l.Value == null || !BenchJson.DeviceKey(l.Source) || !BenchJson.Identifier(l.Zone) || String.IsNullOrWhiteSpace(l.Label) || l.Label.Length > 240 || l.Role == null || l.Role.Length > 30 || (l.Binding != null && l.Binding != "skip" && (l.Binding.Split('/').Length != 3 || !l.Binding.Split('/').All(BenchJson.Identifier)))) || Lights.Select(l => l.Key).Distinct().Count() != Lights.Count || Route.Distinct().Count() != Route.Count || Route.Any(k => Get(k) == null))
            throw new InvalidDataException(Ui.T("Повреждён или несовместим профиль стенда."));
        if (Ignored.Count > 512 || Ignored.Any(s => s == null || s.Split('/').Length != 3 || !s.Split('/').All(BenchJson.Identifier)))
            throw new InvalidDataException(Ui.T("Некорректные исключения профиля."));
        foreach (var l in Lights)
        {
            l.Value.Validate();
            if (l.Capabilities != null)
                l.Capabilities.Validate();
        }

        if (Image != null)
        {
            if (Image.Length > 900000)
                throw new InvalidDataException(Ui.T("Изображение слишком велико."));
            byte[] bytes = Convert.FromBase64String(Image);
            using (var ms = new MemoryStream(bytes))
            using (var picture = System.Drawing.Image.FromStream(ms))
                if (picture.Width != 540 || picture.Height != 540 || picture.RawFormat.Guid != System.Drawing.Imaging.ImageFormat.Jpeg.Guid)
                    throw new InvalidDataException(Ui.T("Для P22 требуется JPEG 540 × 540."));
        }
    }

    internal static BenchProfile Load(string path)
    {
        if (new FileInfo(path).Length > 6 * 1024 * 1024)
            throw new InvalidDataException(Ui.T("Профиль превышает 6 МБ."));
        var bytes = File.ReadAllBytes(path);
        try
        {
            var profile = BenchJson.Read<BenchProfile>(bytes);
            profile.Validate();
            return profile;
        }
        catch (SerializationException)
        {
            StudioScene old = StudioScene.Load(path);
            var p = new BenchProfile
            {
                Name = old.Name,
                Image = old.Image == null ? null : Convert.ToBase64String(old.Image)
            };
            foreach (RigZone z in Rig.Zones)
            {
                var cap = NativeBench.Zone(z);
                var v = BenchValue.From(old[z]);
                v.Fit(cap);
                p.Lights.Add(new BenchLink { Source = NativeBench.Key(z), Zone = z.ToString(), Role = z.ToString(), Label = Rig.Names[(int)z], Value = v, Capabilities = cap });
            }

            if (old.External != null)
                foreach (var e in old.External)
                    p.Lights.Add(new BenchLink { Source = "legacy/" + e.Id, Zone = "main", Role = "External", Label = e.Id, Value = BenchValue.From(e.Style) });
            p.Validate();
            return p;
        }
    }

    internal void Save(string path)
    {
        Validate();
        BenchJson.WriteFile(path, this);
    }
}

internal static class BenchJson
{
    internal static bool Identifier(string s)
    {
        return !String.IsNullOrEmpty(s) && s.Length <= 140 && s.All(c => Char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.');
    }

    internal static bool DeviceKey(string s)
    {
        return s != null && s.Split('/').Length == 2 && s.Split('/').All(Identifier);
    }

    internal static byte[] Bytes<T>(T value)
    {
        using (var s = new MemoryStream())
        {
            new DataContractJsonSerializer(typeof(T)).WriteObject(s, value);
            return s.ToArray();
        }
    }

    internal static T Read<T>(byte[] bytes)
    {
        using (var s = new MemoryStream(bytes, false))
            return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(s);
    }

    internal static void WriteFile<T>(string path, T value,int maximum=Int32.MaxValue,string limitMessage=null)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(path));
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var payload=Bytes(value);
            if(payload.Length>maximum)throw new InvalidDataException(limitMessage);
            File.WriteAllBytes(tmp,payload);
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}

internal static class BenchNames
{
    internal static string Mode(string name)
    {
        LightMode m;
        return Enum.TryParse(name, out m) && Enum.IsDefined(typeof(LightMode), m) ? Ui.T(Rig.Modes[(int)m]) : name;
    }

    internal static bool Role(string text, out RigZone role)
    {
        return Enum.TryParse(text, out role) && Enum.IsDefined(typeof(RigZone), role);
    }

    internal static string State(string s)
    {
        switch (s)
        {
            case "ready":
                return Ui.T("Готово");
            case "busy":
                return Ui.T("Занято другим приложением");
            case "locked":
                return Ui.T("Нужен доступ к памяти");
            case "offline":
                return Ui.T("Отключено");
            case "unknown":
                return Ui.T("Неизвестное устройство");
            case "timeout":
                return Ui.T("Время ответа истекло");
            default:
                return Ui.T("Ошибка");
        }
    }
}
