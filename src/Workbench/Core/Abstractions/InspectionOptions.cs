namespace TiaOpenness.Core.Abstractions
{
    /// <summary>Which inspection rules to run and how strict they are.</summary>
    public class InspectionOptions
    {
        /// <summary>Regex every block name must match. Null disables the rule.</summary>
        public string? BlockNamePattern { get; set; }
        /// <summary>Flag blocks whose header author is empty (not the block comment).</summary>
        public bool RequireBlockComment { get; set; } = true;
        /// <summary>Flag blocks that no other block calls.</summary>
        public bool FindUnusedBlocks { get; set; } = true;
        /// <summary>Flag blocks that are not consistent (need recompiling).</summary>
        public bool FlagInconsistentBlocks { get; set; } = true;
    }
}
