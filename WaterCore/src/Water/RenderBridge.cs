// THE BRIDGE TO THE RENDERER.
//
// Everything here was read out of VRage.Render.dll and VRage.Render11.dll (game build on this machine,
// Render11 sha256 b4a6502f...) before it was written:
//
//   MyRenderProxy.PrepareAddRuntimeModel() / AddRuntimeModel(name, msg)    public
//     Render11 builds the mesh in MyRender11.ProcessMessageInternal: indices -> UInt16 (so < 65,536
//     vertices per model), positions -> half floats, then MyMeshes.CreateRuntimeMesh +
//     UpdateRuntimeMesh. A name that already exists is SKIPPED (MyMeshes.Exists), so every build of a
//     chunk gets a fresh name.
//   MyRenderProxy.CreateRenderEntity(debugName, model, matrix, ..., flags, ...)   public
//     With RenderFlags.ForceOldPipeline (0x800) the actor is built by MyRenderableComponent, which sets
//     proxy.TransparentTechnique = IsTransparent(material.Technique) -- GLASS -> MyTransparentModelPass.
//   MyRenderProxy.RemoveRenderObject(id, ObjectType.Entity)                    public
//   MyTransparentMaterials.AddMaterial / ContainsMaterial                       public
//   MyMeshMaterials1.GetMaterialId(string name, string contentPath, string cm, string ng, string ext,
//                                  MyMeshDrawTechnique)                        INTERNAL -- reflection
//     The exact call Render11 itself makes for rope materials ("__ROPE_MATERIAL"). Registers the mesh
//     material and puts the name in MaterialNameIndex.
//   MyMeshMaterials1.MaterialNameIndex                                          INTERNAL -- reflection
//
// The mesh material must exist before the renderer builds our model, and it must be registered on the
// renderer's own thread. So: a Harmony PREFIX on MyRender11.ProcessMessageInternal. When the message
// about to be processed is one of OUR runtime models (name starts with Brand.ModelPrefix), it registers
// whatever is missing, then lets the renderer carry on. For every other message it is one type check.
// It never throws into the renderer: a fault is recorded, reported by /water, and the bridge stops.
//
// 0.2.0 CRASHED THE GAME HERE, 2026-10-14 15:29 (owner's log): NullReferenceException in
// MyRenderableComponent.CreateRenderableProxyForPart. Read from IL: that method walks
// MyLodMeshInfo.SectionNames with no null check. Meshes loaded from files always get the array
// (MyMeshes.CreatePartInfos writes `new string[Count]`, empty if there are no sections); runtime meshes
// (CreateRuntimeMesh -> StoreLodMeshWithParts) never do. So EVERY runtime model given a render entity
// crashed the renderer, and no offline test could reach that line. Three changes, in depth:
//   1. FIX: a Harmony POSTFIX on the same ProcessMessageInternal sets SectionNames = new string[0] on our
//      runtime mesh's LOD 0 right after the renderer built it -- exactly what a file mesh carries.
//   2. GATE: the prefix REFUSES a CreateRenderEntity for one of our models unless the fix is confirmed
//      for that model. An unknown render id is a no-op on removal (MyIDTracker.FindByID -> null).
//   3. NET: a Harmony FINALIZER on CreateRenderableProxyForPart swallows an exception for OUR actors only,
//      records it, and the plugin takes its water off screen. Everyone else's exceptions pass through.
// Every member the bridge reaches is resolved by Resolve(), which test/BridgeCheck runs offline against
// the real game DLLs, so a renamed or missing member is a failed check here, not a crash there.
//
// The plugin never frees the GPU meshes it adds: there is no public way to, and freeing a mesh an
// actor may still reference is how a renderer crashes. They live until the game exits; /water counts them.
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using VRage.Utils;
using VRageMath;
using VRageRender;
using VRageRender.Import;
using VRageRender.Messages;

namespace HopelessWater
{
    internal static class RenderBridge
    {
        // ------------------------------------------------------------ the members the bridge reaches
        internal sealed class Members
        {
            public MethodInfo Target, GetMaterialId, GetLodMesh, ProxyForPart, FreelistData;
            public FieldInfo NameIndex, RuntimeMeshNameIndex, LodMeshInfos, LodMeshIdIndex, SectionNames;
            public Type MyRenderableComponent;
            public readonly List<string> Missing = new List<string>();
        }

        /// <summary>Resolve every internal the bridge uses. Shared with the offline BridgeCheck.</summary>
        internal static Members Resolve(Func<string, Type> type)
        {
            var m = new Members();
            const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
            const BindingFlags I = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            Type r11 = type("VRageRender.MyRender11"), mm = type("VRageRender.MyMeshMaterials1"), meshes = type("VRageRender.MyMeshes");
            Type meshId = type("VRageRender.MeshId"), lodId = type("VRageRender.LodMeshId"), lodInfo = type("VRageRender.MyLodMeshInfo");
            m.MyRenderableComponent = type("VRage.Render11.Scene.Components.MyRenderableComponent");
            Action<object, string> need = (o, what) => { if (o == null) m.Missing.Add(what); };
            need(r11, "MyRender11"); need(mm, "MyMeshMaterials1"); need(meshes, "MyMeshes"); need(meshId, "MeshId"); need(lodId, "LodMeshId"); need(lodInfo, "MyLodMeshInfo");
            need(m.MyRenderableComponent, "MyRenderableComponent");
            if (m.Missing.Count > 0) return m;
            m.Target = r11.GetMethod("ProcessMessageInternal", S, null, new[] { typeof(MyRenderMessageBase), typeof(int) }, null);
            need(m.Target, "MyRender11.ProcessMessageInternal(MyRenderMessageBase, int)");
            m.GetMaterialId = mm.GetMethod("GetMaterialId", S, null, new[] { typeof(string), typeof(string), typeof(string), typeof(string), typeof(string), typeof(MyMeshDrawTechnique) }, null);
            need(m.GetMaterialId, "MyMeshMaterials1.GetMaterialId(string x5, MyMeshDrawTechnique)");
            m.NameIndex = mm.GetField("MaterialNameIndex", S); need(m.NameIndex, "MyMeshMaterials1.MaterialNameIndex");
            m.RuntimeMeshNameIndex = meshes.GetField("RuntimeMeshNameIndex", S); need(m.RuntimeMeshNameIndex, "MyMeshes.RuntimeMeshNameIndex");
            m.LodMeshInfos = meshes.GetField("LodMeshInfos", S); need(m.LodMeshInfos, "MyMeshes.LodMeshInfos");
            m.GetLodMesh = meshes.GetMethod("GetLodMesh", S, null, new[] { meshId, typeof(int) }, null); need(m.GetLodMesh, "MyMeshes.GetLodMesh(MeshId, int)");
            m.LodMeshIdIndex = lodId.GetField("Index", I); need(m.LodMeshIdIndex, "LodMeshId.Index");
            m.SectionNames = lodInfo.GetField("SectionNames", I); need(m.SectionNames, "MyLodMeshInfo.SectionNames");
            if (m.LodMeshInfos != null) { m.FreelistData = m.LodMeshInfos.FieldType.GetMethod("get_Data", I); need(m.FreelistData, "MyFreelist<MyLodMeshInfo>.Data"); }
            foreach (var mi in m.MyRenderableComponent.GetMethods(I))
                if (mi.Name == "CreateRenderableProxyForPart" && mi.GetParameters().Length == 6) m.ProxyForPart = mi;
            need(m.ProxyForPart, "MyRenderableComponent.CreateRenderableProxyForPart(6 args)");
            if (!typeof(VRage.Render.Scene.Components.MyActorComponent).IsAssignableFrom(m.MyRenderableComponent)) m.Missing.Add("MyRenderableComponent is not a MyActorComponent (the finalizer could not tell our actors apart)");
            return m;
        }

        static Members _m;
        static IDictionary _nameIndex, _runtimeIndex;
        internal static bool Patched;
        internal static string Missing = "not resolved yet";
        internal static volatile string Fault;
        internal static int MaterialsRegistered, TransparentRegistered, ModelsSeen, ModelsFixed, EntitiesRefused, ProxyFaults;
        internal static int ModelsAdded, EntitiesCreated, EntitiesRemoved;
        static readonly HashSet<string> _fixed = new HashSet<string>();                       // render thread only
        static readonly ConcurrentDictionary<uint, byte> _ours = new ConcurrentDictionary<uint, byte>();
        /// <summary>Set (from the render thread) when our water must come off screen; the game thread acts on it.</summary>
        internal static volatile bool TakeDown;

        /// <summary>Find the internals and patch. Safe to call repeatedly until it succeeds.</summary>
        internal static bool TryInit(Harmony harmony)
        {
            if (Patched) return true;
            var m = Resolve(n => AccessTools.TypeByName(n));
            if (m.Missing.Count > 0) { Missing = string.Join(", ", m.Missing); return false; }
            _m = m;
            _nameIndex = m.NameIndex.GetValue(null) as IDictionary;
            _runtimeIndex = m.RuntimeMeshNameIndex.GetValue(null) as IDictionary;
            if (_nameIndex == null || _runtimeIndex == null) { Missing = "material or runtime-mesh index is not a dictionary"; return false; }
            var me = typeof(RenderBridge);
            const BindingFlags SN = BindingFlags.Static | BindingFlags.NonPublic;
            harmony.Patch(m.Target, new HarmonyMethod(me.GetMethod("Prefix", SN)), new HarmonyMethod(me.GetMethod("Postfix", SN)));
            harmony.Patch(m.ProxyForPart, finalizer: new HarmonyMethod(me.GetMethod("ProxyFinalizer", SN)));
            var info = Harmony.GetPatchInfo(m.Target); var info2 = Harmony.GetPatchInfo(m.ProxyForPart);
            Patched = info != null && info.Prefixes.Count > 0 && info.Postfixes.Count > 0 && info2 != null && info2.Finalizers.Count > 0;
            Missing = Patched ? null : "patches did not attach";
            Log.Line("render bridge: " + (Patched ? "patched " + m.Target.DeclaringType.FullName + "." + m.Target.Name + " (prefix + postfix) and "
                + m.ProxyForPart.DeclaringType.Name + "." + m.ProxyForPart.Name + " (finalizer, our actors only)" : Missing));
            return Patched;
        }

        internal static bool Ready { get { return Patched && Fault == null; } }

        // --------------------------------------------------------------- render thread

        // Transparent materials that only billboards use (the moving surface; 0.6.3 also the bubbles under it):
        // registered on THIS thread, the first render message after they are asked for, so the renderer's
        // material table is never written from the game thread while the renderer reads it. 0.6.2 held ONE
        // wanted name, so asking for a second material would have dropped the first (Revale's handoff,
        // 2026-10-16: "RequestTransparent stores one wanted material name and would stop the lake"): it is a
        // queue now, and each name is ready on its own.
        static readonly ConcurrentQueue<KeyValuePair<string, Func<MyTransparentMaterial>>> _want = new ConcurrentQueue<KeyValuePair<string, Func<MyTransparentMaterial>>>();
        static readonly ConcurrentDictionary<string, byte> _asked = new ConcurrentDictionary<string, byte>(), _ready = new ConcurrentDictionary<string, byte>();

        internal static void RequestTransparent(string name, Func<MyTransparentMaterial> make)
        {
            if (_ready.ContainsKey(name) || !_asked.TryAdd(name, 0)) return;
            _want.Enqueue(new KeyValuePair<string, Func<MyTransparentMaterial>>(name, make));
        }

        internal static bool TransparentReady(string name) { return _ready.ContainsKey(name); }

        static bool Prefix(MyRenderMessageBase message)
        {
            // 0.7.0: the shared render hook (HopelessWorlds.RenderHook) runs the water pixels' render-thread work (Pixels.RenderTick)
            KeyValuePair<string, Func<MyTransparentMaterial>> want;
            while (Fault == null && _want.TryDequeue(out want))
            {
                try
                {
                    var id = MyStringId.GetOrCompute(want.Key);
                    if (!MyTransparentMaterials.ContainsMaterial(id))
                    {
                        MyTransparentMaterials.AddMaterial(want.Value());
                        Interlocked.Increment(ref TransparentRegistered);
                        Log.Line("render thread: transparent material '" + want.Key + "' added (billboards)");
                    }
                    _ready[want.Key] = 0;
                }
                catch (Exception ex) { Log.Line("render thread: could not add '" + want.Key + "': " + ex); }
            }
            var add = message as MyRenderMessageAddRuntimeModel;
            if (add != null)
            {
                if (Fault != null || add.Name == null || !add.Name.StartsWith(Brand.ModelPrefix, StringComparison.Ordinal)) return true;
                try
                {
                    Interlocked.Increment(ref ModelsSeen);
                    Ensure(Brand.WaterMaterial, WaterMaterials.Water);
                    Ensure(Brand.ControlMaterial, WaterMaterials.Control);
                    // A lake drawn with the water shader has its own material, carrying its frame.
                    var d = add.ModelData;
                    string mat = d != null && d.Sections != null && d.Sections.Count > 0 ? d.Sections[0].MaterialName : null;
                    WaterSurface surface;
                    if (mat != null && WaterSurfaces.TryGet(MyStringId.GetOrCompute(mat), out surface))
                        Ensure(mat, () => WaterMaterials.Lake(surface));
                }
                catch (Exception ex) { Stop("material registration failed: " + ex); }
                return true;
            }
            var ent = message as MyRenderMessageCreateRenderEntity;
            if (ent != null && ent.Model != null && ent.Model.StartsWith(Brand.ModelPrefix, StringComparison.Ordinal))
            {
                // THE GATE: no entity for a model whose sections were not fixed.
                if (Fault != null || !_fixed.Contains(ent.Model))
                {
                    if (Interlocked.Increment(ref EntitiesRefused) <= 3) Log.Line("render thread: REFUSED an entity for '" + ent.Model + "' -- its mesh was not confirmed safe" + (Fault != null ? " (bridge stopped)" : ""));
                    return false;
                }
            }
            return true;
        }

        static void Postfix(MyRenderMessageBase message)
        {
            var add = message as MyRenderMessageAddRuntimeModel;
            if (add == null || Fault != null || add.Name == null || !add.Name.StartsWith(Brand.ModelPrefix, StringComparison.Ordinal)) return;
            try
            {
                int index;
                string err = FixSections(_m, _runtimeIndex, add.Name, out index);
                if (err != null) { Stop(err); return; }
                _fixed.Add(add.Name);
                if (Interlocked.Increment(ref ModelsFixed) == 1) Log.Line("render thread: runtime mesh sections set on '" + add.Name + "' (lod mesh " + index + "); entities for it are allowed");
            }
            catch (Exception ex) { Stop("section fix failed: " + ex); }
        }

        /// <summary>
        /// Give a runtime mesh's LOD 0 the empty SectionNames a file mesh has. Returns null on success, or
        /// what went wrong. Shared with the offline BridgeCheck, which runs it on a runtime mesh made by the
        /// renderer's own MyMeshes.CreateRuntimeMesh.
        /// </summary>
        internal static string FixSections(Members m, IDictionary runtimeIndex, string name, out int index)
        {
            index = -1;
            var key = MyStringId.GetOrCompute(name);
            if (!runtimeIndex.Contains(key)) return "runtime mesh '" + name + "' is not in RuntimeMeshNameIndex after the renderer built it";
            object meshId = runtimeIndex[key];
            object lod = m.GetLodMesh.Invoke(null, new[] { meshId, (object)0 });
            index = (int)m.LodMeshIdIndex.GetValue(lod);
            var data = (Array)m.FreelistData.Invoke(m.LodMeshInfos.GetValue(null), null);
            object info = data.GetValue(index);                 // a boxed copy of the struct
            if (m.SectionNames.GetValue(info) == null)
            {
                m.SectionNames.SetValue(info, new string[0]);
                data.SetValue(info, index);                     // written back into the renderer's own array
            }
            object check = data.GetValue(index);
            return m.SectionNames.GetValue(check) == null ? "SectionNames did not stick on '" + name + "'" : null;
        }

        /// <summary>THE NET: an exception building a proxy for one of OUR actors is swallowed and stops the water.</summary>
        static Exception ProxyFinalizer(object __instance, Exception __exception)
        {
            if (__exception == null) return null;
            bool ours = false;
            try
            {
                var comp = __instance as VRage.Render.Scene.Components.MyActorComponent;
                var actor = comp != null ? comp.Owner : null;
                ours = actor != null ? _ours.ContainsKey(actor.ID) : _ours.Count > 0;
            }
            catch { ours = false; }
            if (!ours) return __exception;
            Interlocked.Increment(ref ProxyFaults);
            Stop("the renderer threw building one of our water proxies; it was caught and the water taken down: " + __exception);
            return null;
        }

        internal static bool IsOurs(uint id) { return _ours.ContainsKey(id); }

        internal static void StopFromShader(string why) { Stop(why); }

        static void Stop(string why)
        {
            if (Fault == null) Fault = why;
            TakeDown = true;
            try { Log.Line("render bridge STOPPED (water drawing off for this run): " + why); } catch { }
        }

        static void Ensure(string name, Func<MyTransparentMaterial> make)
        {
            var id = MyStringId.GetOrCompute(name);
            if (!MyTransparentMaterials.ContainsMaterial(id))
            {
                MyTransparentMaterials.AddMaterial(make());
                Interlocked.Increment(ref TransparentRegistered);
                Log.Line("render thread: transparent material '" + name + "' added");
            }
            if (!_nameIndex.Contains(id))
            {
                _m.GetMaterialId.Invoke(null, new object[] { name, null, "", "", "", MyMeshDrawTechnique.GLASS });
                Interlocked.Increment(ref MaterialsRegistered);
                Log.Line("render thread: GLASS mesh material '" + name + "' registered; in the name index now: " + _nameIndex.Contains(id));
            }
        }

        // --------------------------------------------------------------- game thread

        internal static uint Show(string modelName, MeshData mesh, string material, Vector3D origin)
        {
            return Show(modelName, mesh, material, MatrixD.CreateTranslation(origin));
        }

        /// <summary>Send one mesh as a runtime model and show it with a world matrix. Returns the render id, or uint.MaxValue.</summary>
        internal static uint Show(string modelName, MeshData mesh, string material, MatrixD world)
        {
            if (!Ready) return uint.MaxValue;
            var msg = MyRenderProxy.PrepareAddRuntimeModel();
            var d = msg.ModelData;
            d.Positions.AddRange(mesh.Positions);
            d.Normals.AddRange(mesh.Normals);
            d.Tangents.AddRange(mesh.Tangents);
            d.TexCoords.AddRange(mesh.UV);
            d.Indices.AddRange(mesh.Indices);
            d.AABB = mesh.Box;
            d.Sections.Add(new MyRuntimeSectionInfo { IndexStart = 0, TriCount = mesh.Indices.Count / 3, MaterialName = material });
            MyRenderProxy.AddRuntimeModel(modelName, msg);
            ModelsAdded++;
            var flags = RenderFlags.Visible | RenderFlags.ForceOldPipeline | RenderFlags.NoBackFaceCulling;
            uint id = MyRenderProxy.CreateRenderEntity(modelName, modelName, world,
                MyMeshDrawTechnique.MESH, flags, CullingOptions.Default, Color.White, Vector3.Zero,
                0f, float.MaxValue, 0, 1f, false, false);
            _ours[id] = 0;
            EntitiesCreated++;
            return id;
        }

        internal static void Hide(uint id)
        {
            if (id == uint.MaxValue) return;
            byte b; _ours.TryRemove(id, out b);
            try { MyRenderProxy.RemoveRenderObject(id, MyRenderProxy.ObjectType.Entity, false); EntitiesRemoved++; }
            catch (Exception ex) { Log.Line("remove render object " + id + " failed: " + ex); }
        }

        internal static string Status()
        {
            return "renderer: " + (Patched ? "patched" : "NOT patched (" + Missing + ")")
                 + (Fault != null ? " -- STOPPED, see the log" : "")
                 + "; materials " + MaterialsRegistered + " mesh / " + TransparentRegistered + " transparent"
                 + "; models sent " + ModelsAdded + ", seen " + ModelsSeen + ", made safe " + ModelsFixed + ", entities refused " + EntitiesRefused + ", proxy faults caught " + ProxyFaults
                 + "; on screen " + (EntitiesCreated - EntitiesRemoved) + " (meshes kept until exit: " + ModelsAdded + ")";
        }
    }
}
