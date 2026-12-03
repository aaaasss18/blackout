// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.Win32;

internal static class LocalState
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "BlackoutP22";
    private const string Preferences = @"Software\Blackout";
    internal const string StartupArgument = "--p22-startup-off";
    internal static string Executable { get { return Assembly.GetExecutingAssembly().Location; } }
    private static readonly string portableFolder = Path.Combine(Path.GetDirectoryName(Executable), "Data");
    internal static readonly bool Portable = File.Exists(Path.Combine(portableFolder, "portable.ini"));
    internal static string InstalledFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blackout"); } }
    internal static string Folder { get { return Portable ? portableFolder : InstalledFolder; } }
    private static string JournalFile { get { return Path.Combine(Folder, "journal.txt"); } }
    private static string PictureFile { get { return Path.Combine(Folder, "screen.jpg"); } }
    private static string StartupCommand { get { return "\"" + Executable + "\" " + StartupArgument; } }

    internal static void SeedPortable()
    {
        if(!Portable)return;
        string done=Path.Combine(portableFolder,".initialized");
        if(File.Exists(done))return;
        try
        {
            foreach(string name in new[]{"desk.bench","desk-reel.json","simulation.bench","simulation-reel.json","bindings.json","fan-layout.json","cooling-curves.json","sensor-pins.json","screen.jpg"})
            {
                string source=Path.Combine(InstalledFolder,name),target=Path.Combine(portableFolder,name);
                if(!File.Exists(target)&&File.Exists(source)&&new FileInfo(source).Length<=24*1024*1024)
                    File.Copy(source,target,false);
            }
            using(var key=Registry.CurrentUser.OpenSubKey(Preferences))
                if(key!=null)
                    foreach(string name in new[]{"BenchLanguage","BenchFlat","BenchScale","BenchQuality","BenchReduce"})
                    {
                        var value=key.GetValue(name);
                        if(value is int && !File.Exists(Path.Combine(portableFolder,"Settings",name+".json")))WriteInt(name,(int)value);
                    }
            File.WriteAllText(done,"Blackout 3");
        }
        catch(IOException) { }
        catch(UnauthorizedAccessException) { }
        catch(System.Security.SecurityException) { }
    }

    internal static bool P22AtLogon
    {
        get
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && String.Equals(key.GetValue(RunName) as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (value)
                {
                    if (StartupCommand.Length > 260)
                        throw new InvalidOperationException(Ui.T("Путь к Blackout слишком длинный для автозапуска Windows."));
                    key.SetValue(RunName, StartupCommand, RegistryValueKind.String);
                }
                else key.DeleteValue(RunName, false);
            }
        }
    }

    internal static int ReadInt(string name, int fallback)
    {
        if (Portable)
        {
            var file = new FileInfo(Path.Combine(portableFolder, "Settings", name + ".json"));
            try
            {
                int value;
                return file.Exists && file.Length < 32 && Int32.TryParse(File.ReadAllText(file.FullName), out value) ? value : fallback;
            }
            catch (IOException) { return fallback; }
            catch (UnauthorizedAccessException) { return fallback; }
        }
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Preferences))
        {
            object value = key == null ? null : key.GetValue(name);
            return value is int ? (int)value : fallback;
        }
    }

    internal static void WriteInt(string name, int value)
    {
        if (Portable)
        {
            BenchJson.WriteFile(Path.Combine(portableFolder, "Settings", name + ".json"), value);
            return;
        }
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Preferences))
            key.SetValue(name, value, RegistryValueKind.DWord);
    }

    internal static byte[] ReadPicture()
    {
        var file = new FileInfo(PictureFile);
        return file.Exists && file.Length <= P22Picture.MaxFileBytes ? P22Picture.Load(PictureFile) : null;
    }

    internal static void WritePicture(byte[] jpeg)
    {
        Directory.CreateDirectory(Folder);
        string temporary = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temporary, jpeg);
            if (File.Exists(PictureFile)) File.Replace(temporary, PictureFile, null);
            else File.Move(temporary, PictureFile);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static string ReadJournal()
    {
        if (!File.Exists(JournalFile)) return "";
        using (var file = new FileStream(JournalFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            long offset = Math.Max(0, file.Length - 48000);
            file.Seek(offset, SeekOrigin.Begin);
            using (var reader = new StreamReader(file, Encoding.UTF8))
            {
                if (offset > 0) reader.ReadLine();
                return reader.ReadToEnd();
            }
        }
    }

    internal static void Log(string message)
    {
        Directory.CreateDirectory(Folder);
        File.AppendAllText(JournalFile, DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + "  " +
            message.TrimEnd() + Environment.NewLine + Environment.NewLine, new UTF8Encoding(false));
    }
}
