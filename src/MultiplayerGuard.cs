using System;
using System.Reflection;

namespace DVCat
{
    // Multiplayer (Nexus mod 1070) is optional. Its public MultiplayerAPI is read by reflection,
    // so DV CAT neither depends on nor bundles it. Info.json declares DV CAT "Client": the cat is
    // local to the player who owns it and is not synchronised.
    //
    // A player who joined someone else's server receives the host's save data and cannot save,
    // so DV CAT stays out of that session: it neither restores the host's cat record nor
    // offers an adoption that could not be kept. Hosts and single player are unchanged.
    internal static class MultiplayerGuard
    {
        static bool probed;
        static PropertyInfo server, client;

        internal static bool JoinedRemote
        {
            get
            {
                if (!probed) Probe();
                if (server == null || client == null) return false;
                try { return client.GetValue(null, null) != null && server.GetValue(null, null) == null; }
                catch { return false; }
            }
        }

        static void Probe()
        {
            probed = true;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name != "MultiplayerAPI") continue;
                try
                {
                    var api = assembly.GetType("MPAPI.MultiplayerAPI", false);
                    server = api?.GetProperty("Server", BindingFlags.Public | BindingFlags.Static);
                    client = api?.GetProperty("Client", BindingFlags.Public | BindingFlags.Static);
                    Main.Entry?.Logger.Log("Multiplayer API found; joined sessions leave the cat at home");
                }
                catch (Exception ex) { Main.Entry?.Logger.Warning("Multiplayer API not readable: " + ex.Message); server = client = null; }
                return;
            }
        }
    }
}
