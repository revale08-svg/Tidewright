// Plugin identity and material/command prefixes for Tidewright (Water subsystem).
// Developed by Revale & ToothlessOneX.
// Internal Prefix ("HopelessWater") is preserved for backward compatibility with existing world saves,
// material names, and shader anchors, while user-facing names display as "Tidewright".
namespace HopelessWater
{
    internal static class Brand
    {
        /// <summary>Plain-text identity and attribution string.</summary>
        internal const string Text = "Tidewright â€” Developed by Revale & ToothlessOneX";

        /// <summary>"HopelessWater" â€” internal prefix for world saves, materials, and runtime model names.</summary>
        internal const string Prefix = "HopelessWater";
        internal const string ChatName = "Tidewright";
        internal const string ProductVersion = "0.2.28";

        /// <summary>"/water".</summary>
        internal const string Command = "/water";

        /// <summary>"HopelessWater/" â€” every runtime model this plugin adds starts with this.</summary>
        internal const string ModelPrefix = Prefix + "/";

        /// <summary>The water's material: a mesh material (GLASS technique) and a transparent material of the same name.</summary>
        internal const string WaterMaterial = Prefix + "_Water";

        /// <summary>The control: the same pipeline, drawn with textures the game ships.</summary>
        internal const string ControlMaterial = Prefix + "_Control";
    }
}
