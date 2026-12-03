// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Threading;

internal static class Ui
{
    internal const string RussianName = "Русский";
    internal static bool English { get; private set; }
    private static readonly Dictionary<string,string> translations;
    private static readonly Dictionary<string,string> original = new Dictionary<string,string>(StringComparer.Ordinal);

    static Ui()
    {
        using (var stream = typeof(Ui).Assembly.GetManifestResourceStream("Blackout.en.json"))
        {
            if (stream == null) throw new InvalidDataException("Missing English language resource.");
            var reader = new DataContractJsonSerializer(typeof(Dictionary<string,string>), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat=true });
            translations=(Dictionary<string,string>)reader.ReadObject(stream);
        }
        foreach (var item in translations) if(!original.ContainsKey(item.Value)) original.Add(item.Value,item.Key);
    }

    internal static void Start(bool test)
    {
        bool english = !test && LocalState.ReadInt("BenchLanguage",CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? 0 : 1) == 1;
        Set(english,false);
    }

    internal static void Set(bool english, bool remember)
    {
        if (remember) LocalState.WriteInt("BenchLanguage",english ? 1 : 0);
        English=english;
        var culture=CultureInfo.GetCultureInfo(english ? "en-US" : "ru-RU");
        CultureInfo.DefaultThreadCurrentUICulture=culture;
        Thread.CurrentThread.CurrentUICulture=culture;
    }

    internal static string T(string key)
    {
        string value;
        return English && key != null && translations.TryGetValue(key,out value) ? value : key;
    }

    // Only built-in descriptors use reverse lookup. User names, plugin names and profile IDs pass through intact.
    internal static string Stock(string value)
    {
        string key;
        if (!English && value != null && original.TryGetValue(value,out key)) return key;
        return T(value);
    }

    internal static string Diagnostic(string value)
    {
        string result = Stock(value);
        if (String.IsNullOrEmpty(value) || result != value || !value.Contains(" · ")) return result;
        return String.Join(" · ", Array.ConvertAll(value.Split(new[] { " · " }, StringSplitOptions.None), Stock));
    }
}
