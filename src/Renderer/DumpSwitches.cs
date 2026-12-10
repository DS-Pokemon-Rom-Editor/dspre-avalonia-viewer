using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using DSPRE;
using DSPRE.HgEngine;
using DSPRE.Resources;

namespace Dspre.Viewer.Renderer
{
    /// <summary>
    /// Sets which dump DSPRE treats as open. Every private member it touches is in this file.
    /// </summary>
    internal static class DumpSwitches
    {
        /// <summary>Language as DSPRE names it, like "US" or "European English".</summary>
        public record Dump(string Id, int Revision, string Version, string Language, string Name)
        {
            public string Key => Id + ":" + Revision;
        }

        private static readonly MethodInfo LoadGameLanguage = typeof(RomInfo).GetMethod("LoadGameLanguage", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingMethodException(nameof(RomInfo), "LoadGameLanguage");

        public static List<Dump> Known() => RomInfo.KnownDumps
            .Where(d => PokeDatabase.System.VersionsDict.ContainsKey(d.id))
            .Select(d =>
            {
                string name = RomInfo.DumpName(d.id, d.rev);
                // "Pokémon HeartGold - US - IPKE rev 0": the middle part is the language.
                string[] parts = name.Split(" - ");
                return new Dump(d.id, d.rev, PokeDatabase.System.VersionsDict[d.id].ToString(), parts.Length > 1 ? parts[1] : d.id, name);
            })
            .ToList();

        public static void Set(string romId, int revision)
        {
            if (!PokeDatabase.System.VersionsDict.TryGetValue(romId, out RomInfo.GameVersions version))
                throw new ArgumentException($"DSPRE doesn't know the game code {romId}.");
            SetStatic(typeof(RomInfo), nameof(RomInfo.RomID), romId);
            SetStatic(typeof(RomInfo), nameof(RomInfo.GameVersion), version);
            SetStatic(typeof(RomInfo), nameof(RomInfo.GameFamily), FamilyOf(version));
            SetStatic(typeof(RomInfo), nameof(RomInfo.RomRevision), revision);
            // DSPRE's code-to-language table, which reads only RomID.
            LoadGameLanguage.Invoke(RuntimeHelpers.GetUninitializedObject(typeof(RomInfo)), null);
            foreach (string name in Setters)
            {
                if (name == "SetKoreanTextNumbers" && RomInfo.GameLanguage != RomInfo.GameLanguages.Korean) continue;
                try { typeof(RomInfo).GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null); }
                catch (Exception e) { Console.Error.WriteLine($"RomInfo.{name} for {romId}: {e.GetBaseException().Message}"); }
            }
        }

        // DSPRE runs these when it opens a ROM. They need only the game and language, unlike the others.
        private static readonly string[] Setters =
        {
            "SetNullEncounterID", "SetPickupTableOffsets", "SetItemTableOffset", "SetItemReferenceOffsets", "SetMartOffsets",
            "SetStarterOffsets", "SetRematchTableOffsets", "SetFieldScriptArchives", "SetupSpawnSettings",
            "SetAbilityNamesTextNumber", "SetPokedexTextNumbers", "SetAttackNamesTextNumber", "SetPokemonNamesTextNumber",
            "SetItemsTextNumber", "SetItemScriptFileNumber", "SetLocationNamesTextNumber", "SetTrainerNamesMessageNumber",
            "SetTrainerClassMessageNumber", "SetTrainerFunnyScriptNumber", "SetTrainerNameLenOffset", "SetBattleTowerTextNumbers",
            "SetMoveTextNumbers", "SetTypesTextNumber", "SetTrainerMessageTextNumber", "SetKoreanTextNumbers",
        };

        private static string _loaded;

        /// <summary>Starts a new session, like a ROM load, when the dump or hg-engine changes.</summary>
        public static bool LoadAs(string dump, bool hgEngine)
        {
            string now = dump + "|" + hgEngine;
            if (now == _loaded) return false;
            _loaded = now;
            ProjectSession.Began();
            return true;
        }

        /// <summary>An hg-engine folder project, as DSPRE's hg-engine gates check for.</summary>
        public static void SetHgEngine(bool on)
        {
            SetStatic(typeof(RomInfo), nameof(RomInfo.IsHGE), on);
            SetStatic(typeof(HgEngineProject), nameof(HgEngineProject.IsLinked), on);
            SetStatic(typeof(HgEngineProject), nameof(HgEngineProject.Enabled), on);
        }

        public static RomInfo.GameFamilies FamilyOf(RomInfo.GameVersions version) => version switch
        {
            RomInfo.GameVersions.Diamond or RomInfo.GameVersions.Pearl => RomInfo.GameFamilies.DP,
            RomInfo.GameVersions.Platinum => RomInfo.GameFamilies.Plat,
            RomInfo.GameVersions.HeartGold or RomInfo.GameVersions.SoulSilver => RomInfo.GameFamilies.HGSS,
            _ => RomInfo.GameFamilies.NULL,
        };

        /// <summary>The setter is internal, so this sets it as Avalonia's previewer does.</summary>
        public static void SetDesignMode(bool on) => SetStatic(typeof(global::Avalonia.Controls.Design), "IsDesignMode", on);

        private static void SetStatic(Type type, string name, object value)
        {
            PropertyInfo property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMemberException(type.FullName, name);
            MethodInfo setter = property.GetSetMethod(true) ?? throw new MissingMemberException(type.FullName, name + " setter");
            setter.Invoke(null, new[] { value });
        }
    }
}
