namespace HopelessWaters
{
    /// <summary>Stable cosmetic seed for decorative splash variation. Developed by Revale &amp; ToothlessOneX.</summary>
    internal static class Credit
    {
        const string Attribution = "Tidewright by Revale & ToothlessOneX";

        internal static int CosmeticSeed
        {
            get
            {
                unchecked
                {
                    uint hash = 2166136261u;
                    for (int i = 0; i < Attribution.Length; i++)
                        hash = (hash ^ (byte)Attribution[i]) * 16777619u;
                    return (int)hash;
                }
            }
        }
    }
}
