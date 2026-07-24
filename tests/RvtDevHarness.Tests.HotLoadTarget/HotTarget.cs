namespace RvtDevHarness.Tests.HotLoadTarget
{
    /// <summary>
    /// The hot-load target exercised by LoaderAlcTests. <see cref="Counter"/> is a STATIC field so a fresh
    /// collectible ALC per invocation is observable: each fresh load starts <see cref="Counter"/> at 0, so
    /// the first <see cref="Ping"/> after a load always returns "counter=1" — the core hot-reload guarantee
    /// that statics do not survive across reloads.
    /// </summary>
    public class HotTarget
    {
        public static int Counter;

        public string Ping()
        {
            Counter++;
            return "counter=" + Counter;
        }
    }
}
