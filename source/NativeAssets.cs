// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class NativeAssets
{
    private static readonly HashSet<string> Loaded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern IntPtr LoadLibraryEx(string path,IntPtr reserved,uint flags);

    internal static byte[] Embedded(string name,string hash)
    {
        using(var input=typeof(NativeAssets).Assembly.GetManifestResourceStream("Blackout.Support."+name))
        using(var bytes=new MemoryStream())
        {
            if(input==null) throw new FileNotFoundException(Ui.T("В сборке отсутствует ")+name);
            input.CopyTo(bytes);bytes.Position=0;Verify(bytes,hash);return bytes.ToArray();
        }
    }
    private static void Verify(Stream stream,string hash)
    {
        using(var sha=SHA256.Create())
            if(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","")!=hash) throw new InvalidDataException(Ui.T("Подпись содержимого вспомогательного файла не совпала."));
    }
    // Load an exact, hash-checked file with dependency search restricted to System32.
    // The open handle denies modifications/deletion while the native module is being mapped.
    internal static void Library(string name,string hash)
    {
        if(name!="PawnIOLib.dll" && name!="hidapi-hotplug.dll") throw new ArgumentOutOfRangeException("name");
        lock(Loaded)
        {
            if(Loaded.Contains(name)) return;
            string sidecar=Path.Combine(Path.GetDirectoryName(typeof(NativeAssets).Assembly.Location),name);
            string path=sidecar;
            if(!File.Exists(path))
            {
                string root=Lighting.IsAdministrator?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Blackout"):LocalState.Folder;
                string directory=Path.Combine(root,"native",hash);
                Directory.CreateDirectory(directory);path=Path.Combine(directory,name);
                if(!File.Exists(path))
                {
                    string temporary=Path.Combine(directory,Guid.NewGuid().ToString("N")+".tmp");
                    try
                    {
                        File.WriteAllBytes(temporary,Embedded(name,hash));
                        try {File.Move(temporary,path);} catch(IOException) {if(!File.Exists(path)) throw;}
                    }
                    finally {if(File.Exists(temporary)) File.Delete(temporary);}
                }
            }
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                Verify(file,hash);
                if(LoadLibraryEx(path,IntPtr.Zero,0x800)==IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(),Ui.T("Не удалось загрузить ")+name);
            }
            Loaded.Add(name);
        }
    }
}
