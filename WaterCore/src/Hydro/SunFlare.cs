// 0.10.0: Revale's SunFlare (Hopeless Water visual9, 2026-10-18), ported unchanged but for the namespace.
// 0.14.0: his visual32 version (the sun's sub-glares' alpha zeroed and restored too), unchanged but for the namespace. Revale's
// visual9 playtest 5 log: "the Sun MyFlareDefinition was found and its Intensity zeroed under water".
//
// THE SUN'S LENS FLARE, OFF UNDER WATER (Revale, visual9). Playtest: with the real sun now refracted through
// the surface, the engine's starburst flare on top of it reads wrong.
//
// NOT read out of the game's DLL (none was available while writing this): the flare is assumed to come
// from a flare definition whose subtype names the sun, with float "Intensity"-like members read while
// drawing. While submerged those members are set to 0 and restored exactly on surfacing or unload. If no
// such definition exists, or the renderer copied the values at load, nothing changes; either way the
// first attempt logs what it found (definition types with "Flare" in their name, their float members)
// so the next revision can target the real member. Harmless if wrong: only values it read are restored.
using System;
using System.Collections.Generic;
using System.Reflection;
using Sandbox.Definitions;
using VRageMath;

namespace HopelessHydro
{
    internal static class SunFlare
    {
        sealed class Saved { internal object Owner; internal MemberInfo Member; internal float Value; }
        sealed class SavedGlare { internal Array Items; internal int Index; internal MemberInfo Color; internal Vector4 Value; }
        static readonly List<Saved> _saved = new List<Saved>();
        static readonly List<SavedGlare> _glares = new List<SavedGlare>();
        static bool _off, _searched;
        internal static string Note = "not tried";

        const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Game thread, every fog update: flare off while 'under', back on otherwise.</summary>
        internal static void Apply(bool under)
        {
            try
            {
                if (under == _off) return;
                if (under) Off(); else On();
            }
            catch (Exception ex) { Note = "failed: " + ex.Message; Log.Line("sun flare: " + Note); _off = under; }
        }

        static void Off()
        {
            _off = true;
            _saved.Clear();
            _glares.Clear();
            var found = new List<string>();
            foreach (var def in MyDefinitionManager.Static.GetAllDefinitions())   // MyDefinitionBase (VRage.Game); typed by inference
            {
                if (def == null || def.GetType().Name.IndexOf("Flare", StringComparison.OrdinalIgnoreCase) < 0) continue;
                string sub = def.Id.SubtypeName ?? "";
                if (!_searched) found.Add(def.GetType().Name + ":" + sub + " [" + FloatMembers(def) + "]");
                if (sub.IndexOf("Sun", StringComparison.OrdinalIgnoreCase) < 0) continue;
                // The renderer may keep drawing cached sub-glares after Intensity
                // changes. Also remove their source alpha, restoring every element
                // on resurfacing. The water's shader sun glint is independent.
                var glareField = def.GetType().GetField("SubGlares", I);
                var glareProp = glareField == null ? def.GetType().GetProperty("SubGlares", I) : null;
                var items = (glareField != null ? glareField.GetValue(def) :
                    glareProp != null && glareProp.CanRead ? glareProp.GetValue(def, null) : null) as Array;
                if (items != null)
                    for (int i = 0; i < items.Length; i++)
                    {
                        object item = items.GetValue(i);
                        if (item == null) continue;
                        var colorField = item.GetType().GetField("Color", I);
                        var colorProp = colorField == null ? item.GetType().GetProperty("Color", I) : null;
                        if ((colorField != null && colorField.IsInitOnly) ||
                            (colorField == null && (colorProp == null || !colorProp.CanRead || !colorProp.CanWrite))) continue;
                        object raw = colorField != null ? colorField.GetValue(item) :
                            colorProp != null && colorProp.CanRead ? colorProp.GetValue(item, null) : null;
                        if (!(raw is Vector4)) continue;
                        var color = (Vector4)raw;
                        if (color.W <= 0) continue;
                        _glares.Add(new SavedGlare { Items = items, Index = i,
                            Color = (MemberInfo)colorField ?? colorProp, Value = color });
                        color.W = 0;
                        if (colorField != null) colorField.SetValue(item, color);
                        else if (colorProp != null && colorProp.CanWrite) colorProp.SetValue(item, color, null);
                        items.SetValue(item, i);
                    }
                foreach (var m in def.GetType().GetMembers(I))
                {
                    if (m.Name.IndexOf("Intensity", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var f = m as FieldInfo; var p = m as PropertyInfo;
                    if (f != null && f.FieldType == typeof(float) && !f.IsInitOnly)
                    { _saved.Add(new Saved { Owner = def, Member = f, Value = (float)f.GetValue(def) }); f.SetValue(def, 0f); }
                    else if (p != null && p.PropertyType == typeof(float) && p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
                    { _saved.Add(new Saved { Owner = def, Member = p, Value = (float)p.GetValue(def, null) }); p.SetValue(def, 0f, null); }
                }
            }
            Note = _saved.Count > 0 || _glares.Count > 0 ? "off under water (" + _saved.Count + " intensity, " + _glares.Count + " sub-glare alpha values zeroed)" : "no sun flare definition found";
            if (!_searched) Log.Line("sun flare: " + Note + "; flare definitions: " + (found.Count == 0 ? "none" : string.Join("; ", found)));
            _searched = true;
        }

        static void On()
        {
            _off = false;
            foreach (var s in _saved)
            {
                var f = s.Member as FieldInfo; var p = s.Member as PropertyInfo;
                if (f != null) f.SetValue(s.Owner, s.Value); else if (p != null) p.SetValue(s.Owner, s.Value, null);
            }
            foreach (var s in _glares)
            {
                object item = s.Items.GetValue(s.Index);
                var f = s.Color as FieldInfo; var p = s.Color as PropertyInfo;
                if (f != null) f.SetValue(item, s.Value);
                else if (p != null) p.SetValue(item, s.Value, null);
                s.Items.SetValue(item, s.Index);
            }
            if (_saved.Count > 0) Note = "restored";
            _saved.Clear();
            _glares.Clear();
        }

        static string FloatMembers(object o)
        {
            var names = new List<string>();
            foreach (var f in o.GetType().GetFields(I)) if (f.FieldType == typeof(float)) names.Add(f.Name);
            foreach (var p in o.GetType().GetProperties(I)) if (p.PropertyType == typeof(float)) names.Add(p.Name);
            return string.Join(",", names);
        }
    }
}
