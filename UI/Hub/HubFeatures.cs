namespace ZerkSense5.UI.Hub;

static class HubFeatures
{
#if STORE
    public static bool Store { get; } = Environment.GetEnvironmentVariable("ZS5_STORE") != "0";
#else
    public static bool Store => false;
#endif
}
