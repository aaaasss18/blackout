// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

[DataContract]
internal sealed class SceneLibrary
{
    internal const int MaximumScenes=24;
    internal const int MaximumBytes=24*1024*1024;
    [DataMember(Name="reelVersion",IsRequired=true)] public int Version=1;
    [DataMember(Name="scenes",IsRequired=true)] public List<BenchProfile> Scenes;

    internal static SceneLibrary Load(string path)
    {
        SceneLibrary library;
        using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
        using(var input=new BinaryReader(file))
        {
            if(file.Length>MaximumBytes)throw new InvalidDataException(Ui.T("Библиотека превышает 24 МБ."));
            library=BenchJson.Read<SceneLibrary>(input.ReadBytes((int)file.Length));
        }
        if(library==null)throw new InvalidDataException(Ui.T("Некорректная библиотека сцен."));
        library.Validate();
        return library;
    }

    internal void Save(string path)
    {
        Validate();
        BenchJson.WriteFile(path,this,MaximumBytes,Ui.T("Библиотека превышает 24 МБ."));
    }

    private void Validate()
    {
        if(Version!=1 || Scenes==null || Scenes.Count==0 || Scenes.Count>MaximumScenes || Scenes.Any(s=>s==null))
            throw new InvalidDataException(Ui.T("Некорректная библиотека сцен."));
        foreach(var scene in Scenes)scene.Validate();
    }

    internal sealed class Merge
    {
        internal readonly List<BenchProfile> Add=new List<BenchProfile>();
        internal int Duplicates;
    }

    internal Merge Plan(IEnumerable<BenchProfile> current)
    {
        var taken=current.ToList();
        var merge=new Merge();
        foreach(var source in Scenes)
        {
            var candidate=source.Copy();
            int suffix=2;
            for(;;)
            {
                var collisions=taken.Where(p=>NameMatches(p,candidate)).ToArray();
                if(collisions.Length==0)
                {
                    taken.Add(candidate);merge.Add.Add(candidate);
                    break;
                }
                var encoded=BenchJson.Bytes(candidate);
                if(collisions.Any(p=>encoded.SequenceEqual(BenchJson.Bytes(p))))
                {
                    merge.Duplicates++;
                    break;
                }
                string tail=" ("+(suffix++).ToString(CultureInfo.InvariantCulture)+")";
                candidate.Name=source.Name.Substring(0,Math.Min(source.Name.Length,100-tail.Length)).TrimEnd()+tail;
                candidate.StockName=null;
            }
        }
        return merge;
    }

    private static bool NameMatches(BenchProfile a,BenchProfile b)
    {
        return StringComparer.OrdinalIgnoreCase.Equals(a.Name,b.Name) || StringComparer.OrdinalIgnoreCase.Equals(a.DisplayName,b.DisplayName) ||
            StringComparer.OrdinalIgnoreCase.Equals(a.Name,b.DisplayName) || StringComparer.OrdinalIgnoreCase.Equals(a.DisplayName,b.Name);
    }
}
