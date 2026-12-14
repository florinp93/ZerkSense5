namespace ZerkSense5.Hardware;

sealed record SpecEstimate(int Level, string Label, string Detail)
{
    public const string Note = "Estimated from the game's system requirements and the parts in your PC. Real frame rates show here once enough players with a PC like yours share this game.";
}
