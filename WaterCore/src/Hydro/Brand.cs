// Plugin identity and command prefix for Tidewright (Hydro subsystem).
// Developed by Revale & ToothlessOneX.
// Internal Prefix ("HopelessHydro") is preserved for backward compatibility with existing world saves
// and material names, while user-facing names display as "Tidewright".
namespace HopelessHydro
{
    internal static class Brand
    {
        /// <summary>Plain-text identity and attribution string.</summary>
        internal const string Text = "Tidewright — Developed by Revale & ToothlessOneX";

        /// <summary>"HopelessHydro" — internal prefix for world saves and log/material names.</summary>
        internal const string Prefix = "HopelessHydro";
        internal const string ChatName = "Tidewright";
        internal const string ProductVersion = "0.2.29";

        /// <summary>"/hydro".</summary>
        internal const string Command = "/hydro";
    }
}
