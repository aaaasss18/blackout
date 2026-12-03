// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

internal enum RigZone { Gpu, Ram1, Ram2, Board, Header1, Header2, Header3, Screen }
internal enum LightMode { Off, Solid, Breath, Flash, Rainbow, Chase, Picture }

internal static class Rig
{
    internal const int All = 255;
    internal static readonly RigZone[] Zones = (RigZone[])Enum.GetValues(typeof(RigZone));
    internal static readonly string[] Names = { "Видеокарта", "Память · модуль 1", "Память · модуль 2",
        "Подсветка платы", "Разъём ARGB 1", "Разъём ARGB 2", "Разъём ARGB 3", "Экран водянки" };
    internal static readonly string[] Modes = { "Выключено", "Постоянный", "Дыхание", "Мигание", "Радуга", "Бегущий свет", "Изображение" };
    internal static int Bit(RigZone zone) { return 1 << (int)zone; }
    internal static bool Includes(int mask, RigZone zone) { return (mask & Bit(zone)) != 0; }
    internal static DevicePart Part(RigZone zone)
    {
        switch (zone)
        {
            case RigZone.Gpu: return DevicePart.Gpu;
            case RigZone.Ram1: case RigZone.Ram2: return DevicePart.Memory;
            case RigZone.Screen: return DevicePart.Screen;
            default: return DevicePart.Board;
        }
    }
    internal static IEnumerable<LightMode> Available(RigZone zone)
    {
        if (zone == RigZone.Screen) return new[] { LightMode.Off, LightMode.Solid, LightMode.Picture };
        return new[] { LightMode.Off, LightMode.Solid, LightMode.Breath, LightMode.Flash, LightMode.Rainbow, LightMode.Chase };
    }
    internal static bool Colored(LightMode mode) { return mode != LightMode.Off && mode != LightMode.Rainbow && mode != LightMode.Picture; }
    internal static bool Dynamic(LightMode mode) { return mode == LightMode.Breath || mode == LightMode.Flash || mode == LightMode.Rainbow || mode == LightMode.Chase; }
    internal static bool HasLevel(RigZone zone, LightMode mode) { return mode != LightMode.Off && (mode != LightMode.Rainbow || zone == RigZone.Gpu); }
    internal static bool HasSpeed(RigZone zone, LightMode mode) { return Dynamic(mode) && Part(zone) != DevicePart.Board; }
    internal static bool CanReverse(RigZone zone, LightMode mode)
    {
        return (mode == LightMode.Rainbow && (zone == RigZone.Gpu || Part(zone) == DevicePart.Memory))
            || (mode == LightMode.Chase && Part(zone) == DevicePart.Memory);
    }
    internal static int MaxSpeed(RigZone zone) { return zone == RigZone.Gpu ? 3 : 5; }
    internal static int Level(RigZone zone, int value)
    {
        return zone == RigZone.Gpu ? Math.Max(20, Math.Min(100, ((value + 10) / 20) * 20)) : Math.Max(1, Math.Min(100, value));
    }
}

[DataContract]
internal sealed class LightStyle
{
    [DataMember(Name="mode", IsRequired=true)] public LightMode Mode;
    [DataMember(Name="rgb", IsRequired=true)] public int Rgb;
    [DataMember(Name="level", IsRequired=true)] public int Level;
    [DataMember(Name="speed", IsRequired=true)] public int Speed;
    [DataMember(Name="reverse")] public bool Reverse;
    [DataMember(Name="rotation")] public int Rotation;

    internal byte Red { get { return (byte)(Rgb >> 16); } }
    internal byte Green { get { return (byte)(Rgb >> 8); } }
    internal byte Blue { get { return (byte)Rgb; } }
    internal byte Dim(byte channel) { return (byte)((channel * Level + 50) / 100); }
    internal LightStyle Copy() { return (LightStyle)MemberwiseClone(); }
    internal void Validate(RigZone zone)
    {
        if (!Rig.Available(zone).Contains(Mode) || Rgb < 0 || Rgb > 0xFFFFFF || Level < 1 || Level > 100 ||
            Rig.Level(zone, Level) != Level || Speed < 1 || Speed > Rig.MaxSpeed(zone) || Rotation < 0 || Rotation > 3 ||
            (zone != RigZone.Screen && Rotation != 0))
            throw new InvalidDataException(Ui.T("Недопустимые настройки зоны «") + Rig.Names[(int)zone] + "».");
    }
    internal string EncodeRam()
    {
        return String.Format(CultureInfo.InvariantCulture, "{0:X1}{1:X6}{2:X2}{3:X1}{4}", (int)Mode, Rgb, Level, Speed, Reverse ? 1 : 0);
    }
    internal static LightStyle DecodeRam(string code)
    {
        if (code == "-") return null;
        if (code == null || code.Length != 11 || !code.All(Uri.IsHexDigit) || (code[10] != '0' && code[10] != '1'))
            throw new InvalidDataException(Ui.T("Некорректная команда памяти."));
        var value = new LightStyle { Mode = (LightMode)Convert.ToInt32(code.Substring(0,1),16),
            Rgb = Convert.ToInt32(code.Substring(1,6),16), Level = Convert.ToInt32(code.Substring(7,2),16),
            Speed = Convert.ToInt32(code.Substring(9,1),16), Reverse = code[10] == '1' };
        value.Validate(RigZone.Ram1);
        return value;
    }
}

[DataContract]
internal sealed class StudioScene
{
    [DataMember(Name="version", IsRequired=true)] public int Version = 1;
    [DataMember(Name="name", IsRequired=true)] public string Name;
    [DataMember(Name="zones", IsRequired=true)] public LightStyle[] Styles;
    [DataMember(Name="jpeg", EmitDefaultValue=false)] private string imageData;
    [IgnoreDataMember] internal byte[] Image;
    [DataMember(Name="devices",EmitDefaultValue=false)] public List<ExternalSetting> External;
    internal LightStyle this[RigZone zone] { get { return Styles[(int)zone]; } }
    internal const int MaxImage = 640 * 1024;
    internal const int MaxFile = 1024 * 1024;
    internal static readonly string[] PresetNames = { "Лунный лёд", "Северное сияние", "Янтарь", "Темнота" };
    private static readonly int[][] Colors = {
        new[] { 0x9ADDF5,0xC2D7FF,0xACBAFE,0x82BBCE,0xA2C8F2,0xA2C8F2,0xA2C8F2,0xB1D6EC },
        new[] { 0x60E0C3,0x80CFFF,0xB894FF,0x62B4D2,0x81D0F9,0x938AFB,0x66D6BD,0x6CCDDC },
        new[] { 0xFFA65A,0xFFD092,0xF6A377,0xDB8B51,0xF6B761,0xDE8850,0xFFD8AA,0xECA46F } };
    internal static StudioScene Preset(int index)
    {
        if (index < 0 || index > 3) throw new ArgumentOutOfRangeException("index");
        var scene = new StudioScene { Name = PresetNames[index], Styles = new LightStyle[Rig.Zones.Length] };
        foreach (RigZone zone in Rig.Zones)
        {
            LightMode mode = index == 3 ? LightMode.Off : zone == RigZone.Screen ? LightMode.Picture : LightMode.Solid;
            if (index == 1 && Rig.Part(zone) == DevicePart.Memory) mode = LightMode.Breath;
            scene.Styles[(int)zone] = new LightStyle { Mode = mode, Rgb = Colors[index % 3][(int)zone],
                Level = Rig.Level(zone, zone == RigZone.Screen ? 65 : 80), Speed = zone == RigZone.Gpu ? 2 : 3 };
        }
        return scene;
    }
    internal StudioScene Copy()
    {
        return new StudioScene { Version = Version, Name = Name, Styles = Styles.Select(style => style.Copy()).ToArray(), Image = Image,
            External=External==null?null:External.Select(e=>new ExternalSetting { Id=e.Id,Style=e.Style.Copy() }).ToList() };
    }
    internal LightStyle For(ExternalDevice device,bool create)
    {
        ExternalSetting item=External==null?null:External.FirstOrDefault(e=>e.Id==device.Id);
        if(item!=null) return item.Style;
        var style=device.Fallback(this);
        if(create)
        {
            if(External==null) External=new List<ExternalSetting>();
            if(External.Count>=256) throw new InvalidDataException(Ui.T("В профиле уже 256 устройств."));
            External.Add(new ExternalSetting { Id=device.Id,Style=style });
        }
        return style;
    }
    internal void Validate()
    {
        if (Version != 1 || String.IsNullOrWhiteSpace(Name) || Name.Length > 100 || Name.Any(Char.IsControl)
            || Styles == null || Styles.Length != Rig.Zones.Length || Styles.Any(style => style == null))
            throw new InvalidDataException(Ui.T("Формат профиля Blackout не поддерживается."));
        foreach (RigZone zone in Rig.Zones) this[zone].Validate(zone);
        if(External!=null)
        {
            if(External.Count>256) throw new InvalidDataException(Ui.T("Слишком много устройств в профиле."));
            var ids=new HashSet<string>();
            foreach(var item in External)
            {
                if(item==null || item.Id==null || item.Id.Length!=68 || !(item.Id.StartsWith("win-") || item.Id.StartsWith("usb-") || item.Id.StartsWith("pci-")) ||
                    !item.Id.Substring(4).All(Uri.IsHexDigit) || !ids.Add(item.Id) || item.Style==null)
                    throw new InvalidDataException(Ui.T("Некорректный идентификатор устройства профиля."));
                item.Style.Validate(RigZone.Ram1);
            }
        }
    }
    internal void Save(string path,bool useFileName=true)
    {
        var stored = Copy();
        if(useFileName) stored.Name = Path.GetFileNameWithoutExtension(path);
        stored.Validate();
        if (Image != null) stored.imageData = Convert.ToBase64String(Image);
        string tmp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                new DataContractJsonSerializer(typeof(StudioScene)).WriteObject(file, stored);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    internal static StudioScene Load(string path)
    {
        StudioScene scene;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length > MaxFile) throw new InvalidDataException(Ui.T("Профиль превышает 1 МБ."));
            scene = (StudioScene)new DataContractJsonSerializer(typeof(StudioScene)).ReadObject(file);
        }
        if (scene == null) throw new InvalidDataException(Ui.T("Пустой профиль."));
        scene.Validate();
        if (scene.imageData != null)
        {
            byte[] jpeg = Convert.FromBase64String(scene.imageData);
            if (jpeg.Length == 0 || jpeg.Length > MaxImage) throw new InvalidDataException(Ui.T("Слишком большое изображение профиля."));
            using (var stream = new MemoryStream(jpeg))
            using (var picture = System.Drawing.Image.FromStream(stream))
            {
                if (picture.RawFormat.Guid != ImageFormat.Jpeg.Guid || picture.Width != 540 || picture.Height != 540)
                    throw new InvalidDataException(Ui.T("Экрану требуется JPEG 540 × 540."));
            }
            scene.Image = jpeg;
            scene.imageData = null;
        }
        return scene;
    }
}
