// Read-only: checks that the app recognizes the connected keyboard and can read its lighting.
static class RealRead { static void Main() { try { System.Console.WriteLine("recognized, effect/speed/brightness: " + new KeyRemapper.KeyboardLighting().Read()); } catch (System.Exception e) { System.Console.WriteLine("FAIL " + e.Message); } } }
