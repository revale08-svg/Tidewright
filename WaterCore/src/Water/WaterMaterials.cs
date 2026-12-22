// WHAT THE WATER IS DRAWN WITH.
//
// Read out of VRage.Render11 on 2026-10-14, the whole chain a runtime model's section goes through:
//   1. MyMeshMaterials1.GetMaterialId(section.MaterialName) -- the mesh material, by name. It must
//      already be registered, with technique GLASS (15).
//   2. MyTechniqueExtensions.IsTransparent(GLASS) is true, so the proxy is drawn by
//      MyTransparentModelPass and never by the opaque GBuffer pass.
//   3. MyTransparentModelPass looks up MyTransparentMaterials.TryGetMaterial(the SAME name) and feeds
//      its numbers to Geometry\Materials\Glass\Pixel.hlsl: Color, ColorAdd, Shadow/LightMultiplier,
//      Reflectivity, Fresnel (Schlick), ReflectionShadow, Gloss, GlossTextureAdd, SpecularColorFactor,
//      and its Texture / GlossTexture.
// So each material here is registered twice under one name: a GLASS mesh material, and a transparent
// material carrying the look. Both registrations happen on the render thread (RenderBridge).
//
// THE CONTROL draws through exactly the same chain with textures the game ships and AquariumGlass's
// numbers from Content\Data\TransparentMaterials.sbc -- the stock material that is literally water
// behind glass. If the control shows and the water does not, the fault is in our textures; if neither
// shows, it is upstream of the material.
using System;
using System.IO;
using VRage.Utils;
using VRageMath;
using VRageRender;

namespace HopelessWater
{
    internal static class WaterMaterials
    {
        internal static string WaterTexture, WaterGloss;
        internal static string TextureError;

        /// <summary>Write the water's own textures into the plugin's folder (only if they differ).</summary>
        internal static void WriteTextures(string folder)
        {
            try
            {
                string dir = Path.Combine(folder, "Textures");
                Directory.CreateDirectory(dir);
                WaterTexture = Path.Combine(dir, Brand.Prefix + "_Water_ca.dds");
                WaterGloss = Path.Combine(dir, Brand.Prefix + "_Water_ng.dds");
                // Colour: white, fully opaque -- the tint and the opacity come from the material's
                // Color, which the shader multiplies by this. Gloss: a flat normal and gloss 0.9 in alpha
                // (the glass shader reads only .w of this texture).
                WriteIfDifferent(WaterTexture, Dds.Dxt5(256, 256, (x, y) => new Dds.Rgba(255, 255, 255, 255)));
                WriteIfDifferent(WaterGloss, Dds.Dxt5(256, 256, (x, y) => new Dds.Rgba(128, 128, 255, 230)));
                TextureError = null;
            }
            catch (Exception ex) { TextureError = ex.ToString(); Log.Line("textures: could not write -- " + ex); }
        }

        static void WriteIfDifferent(string path, byte[] bytes)
        {
            if (File.Exists(path))
            {
                var old = File.ReadAllBytes(path);
                if (old.Length == bytes.Length)
                {
                    bool same = true;
                    for (int i = 0; i < old.Length && same; i++) same = old[i] == bytes[i];
                    if (same) return;
                }
            }
            File.WriteAllBytes(path, bytes);
            Log.Line("textures: wrote " + path + " (" + bytes.Length + " B)");
        }

        /// <summary>The water. Numbers chosen for open fresh water seen from above: mostly see-through
        /// close up, a cool blue-green body, strong grazing-angle reflection, a tight sun highlight.</summary>
        internal static MyTransparentMaterial Water()
        {
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(Brand.WaterMaterial), MyTransparentMaterialTextureType.FileTexture,
                WaterTexture, WaterGloss,
                1f, true, false,
                new Vector4(0.30f, 0.57f, 0.48f, 0.30f),   // Color: teal fallback if the custom surface shader is unavailable
                new Vector4(0.00f, 0.035f, 0.025f, 0.25f), // ColorAdd: a little scattered green-blue, more opacity
                new Vector4(0f, 0f, 0f, 2.0f),             // ShadowMultiplier (AquariumGlass)
                new Vector4(0.12f, 0.12f, 0.12f, 0.12f),   // LightMultiplier
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f,
                reflectivity: 0.35f, alphaCutout: false, targetSize: null,
                fresnel: 1.6f, reflectionShadow: 0.3f, gloss: 0.85f, glossTextureAdd: 0.1f, specularColorFactor: 14f);
        }

        // THE LAKE WATER (drawn by our own shader, shaders/Pixel.hlsl), per lake. The numbers mean what
        // that shader says they mean; the transparent material is only how they reach it.
        //
        // Extinction per metre, per channel -- what decides how fast the bottom disappears and what colour
        // deep water turns. Pure water absorbs (Pope & Fry 1997, Applied Optics 36:8710): 0.34 /m at
        // 650 nm (red), 0.057 /m at 550 nm (green), 0.009 /m at 450 nm (blue). A clear lake adds
        // particles (broadband, ~0.06 /m) and dissolved organic matter (rising toward blue, ~0.04 /m there),
        // which is what makes lakes greener than the open sea. Sum: red 0.40, green 0.12, blue 0.11 --
        // the bottom is still seen through 5 m of water, red is mostly gone by 3 m, and deep water is a
        // blue-green, never black (the green and blue terms are small).
        internal static readonly Vector3 LakeExtinction = new Vector3(0.40f, 0.12f, 0.11f);
        internal const float LakeBody = 0.6f, LakeReflect = 1.0f, LakeGloss = 0.93f, LakeRefract = 0.035f, LakeSun = 1.0f, LakeShoreFade = 0.12f;

        internal static MyTransparentMaterial Lake(WaterSurface s)
        {
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(s.Material), MyTransparentMaterialTextureType.FileTexture,
                WaterTexture, WaterGloss,
                s.Wind,                                         // softParticleDistanceScale: the wind direction (fixed per lake)
                true, false,
                new Vector4(LakeExtinction, LakeBody),          // Color: extinction per metre, body strength
                new Vector4(s.E1, 0f),                          // ColorAdd: east axis, scene-bound flag (per draw)
                new Vector4(0f, 0f, 0f, s.Amp),                 // ShadowMultiplier: origin - camera (per draw), amplitude
                new Vector4(s.Up, s.Gravity),                   // LightMultiplier: up, gravity
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f,
                reflectivity: LakeReflect, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: LakeShoreFade, gloss: LakeGloss, glossTextureAdd: LakeRefract, specularColorFactor: LakeSun);
        }

        /// <summary>
        /// THE MOVING SURFACE (MovingSurface, triangle billboards). Each triangle carries its own colour
        /// and coverage (WaterLook), so the material is plain: our white texture, no colour of its own,
        /// lit by the sun and the sky at each vertex (CanBeAffectedByOtherLights -> the billboard shader's
        /// LIT_PARTICLE variant: MyBillboardRenderer reads that flag), no engine reflection (ours is in the
        /// colour). Soft-particle fade 1.5: the water thins out where it meets the ground instead of ending
        /// in a hard line (the fade's length is the shader's; the number is CHOSEN).
        /// </summary>
        internal static MyTransparentMaterial Surface() { return Surface(false); }
        internal static MyTransparentMaterial SurfaceFoam() { return Surface(true); }
        static MyTransparentMaterial Surface(bool textured)
        {
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(Brand.WaterMaterial + (textured ? "_SurfaceFoam7" : "_Surface")), MyTransparentMaterialTextureType.FileTexture,
                textured ? Revale.WaterVisuals.VisualSupport.DetailTexture : WaterTexture, WaterGloss,
                textured ? 1f : 1.5f, true, false,
                Vector4.One, Vector4.Zero,
                new Vector4(0f, 0f, 0f, 2.0f), new Vector4(0.12f, 0.12f, 0.12f, 0.12f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f,
                reflectivity: 0f, alphaCutout: false, targetSize: null,
                fresnel: 1f, reflectionShadow: 0f, gloss: 0f, glossTextureAdd: 0f, specularColorFactor: 0f);
        }

        /// <summary>The control: AquariumGlass's numbers, the game's own textures.</summary>
        internal static MyTransparentMaterial Control()
        {
            return new MyTransparentMaterial(
                MyStringId.GetOrCompute(Brand.ControlMaterial), MyTransparentMaterialTextureType.FileTexture,
                "Textures\\Particles\\WhiteBlock.dds", "Textures\\Models\\Cubes\\Chrome_ng.dds",
                1f, true, false,
                new Vector4(1.1f, 1.1f, 1.1f, 0.3f),
                new Vector4(0f, 0.10f, 0.20f, 0.5f),
                new Vector4(0f, 0f, 0f, 2.0f),
                new Vector4(0.1f, 0.1f, 0.1f, 0.1f),
                false, false,
                useAtlas: false, alphaMistingStart: 1f, alphaMistingEnd: 4f, alphaSaturation: 1f,
                reflectivity: 0.5f, alphaCutout: false, targetSize: null,
                fresnel: 0.8f, reflectionShadow: 0.3f, gloss: 0.7f, glossTextureAdd: 0.55f, specularColorFactor: 12f);
        }
    }
}
