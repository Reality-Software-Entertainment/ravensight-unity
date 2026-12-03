using System;
using System.Collections.Generic;
using System.Text;

namespace RealitySE
{
    /// <summary>
    /// The game's 3D view for a Ravensight playtest (PAUSE_HOOK_CONTRACT.md
    /// section 9): the camera, the tracked player body and the level's bounds,
    /// in metres with Y up. The runner reads it through the pause hook to find
    /// a player stuck on geometry or fallen out of the world, a camera inside a
    /// wall or upside down, and moves that make no progress. It is answered
    /// only to the local runner that launched the game; nothing is sent to
    /// Ravensight.
    /// </summary>
    public sealed class RavensightView3d
    {
        /// <summary>The camera the player sees through. Without one there is no view.</summary>
        public RavensightCamera3d Camera;
        /// <summary>The tracked player body, or null.</summary>
        public RavensightBody3d Player;
        /// <summary>The bounds of the level's static solid geometry, or null.</summary>
        public RavensightBounds3d World;
        /// <summary>The game's own pause (a pause menu), never the playtest's pause.</summary>
        public bool GamePaused;
    }

    public sealed class RavensightCamera3d
    {
        public double[] Position;
        /// <summary>Need not be unit length; the SDK scales it.</summary>
        public double[] Forward;
        public double[] Up;
        /// <summary>Solid geometry within the near plane distance, not counting the player or what the camera rides on.</summary>
        public bool Obstructed;
        public string ObstructedBy;
    }

    public sealed class RavensightBody3d
    {
        public string Name;
        public double[] Position;
        /// <summary>Metres per second.</summary>
        public double[] Velocity;
        public bool Grounded;
        /// <summary>The last move was blocked by a wall; false when the engine cannot tell.</summary>
        public bool AgainstWall;
    }

    public sealed class RavensightBounds3d
    {
        public double[] Min;
        public double[] Max;
    }

    /// <summary>
    /// What the SDK sends for a view (contract section 9, "What an SDK sends";
    /// vectors view3d.encode). Engine free.
    /// </summary>
    public static class RavensightView3dWire
    {
        public const int MaxBytes = 4096;
        public const int MaxNameChars = 64;
        public const double MaxAbs = 1000000.0;
        public const double MinDirection = 0.000001;

        /// <summary>The capabilities with the view offered: never for a "none" hello.</summary>
        public static List<object> Capabilities(Dictionary<string, object> mode, bool view3d)
        {
            List<object> caps = new List<object>((List<object>)mode["capabilities"]);
            if (view3d && !"none".Equals(mode["pause_mode"])) caps.Add("view3d");
            return caps;
        }

        /// <summary>
        /// Whether a contact blocks sideways movement: its normal is within 45
        /// degrees of level (contract section 9, <c>player.against_wall</c>), so
        /// a floor or a ceiling is not a wall. Y is up. A zero or non finite
        /// normal is not a wall.
        /// </summary>
        public static bool IsWallNormal(double x, double y, double z)
        {
            double length = Math.Sqrt(x * x + y * y + z * z);
            if (double.IsNaN(length) || double.IsInfinity(length) || length < MinDirection) return false;
            return Math.Abs(y) / length <= Math.Sqrt(0.5) + 1e-9;
        }

        /// <summary>Rounded to 3 decimals, half away from zero, never -0.</summary>
        public static double Round3(double value)
        {
            return Math.Round(value * 1000.0, MidpointRounding.AwayFromZero) / 1000.0 + 0.0;
        }

        private sealed class Check
        {
            public bool Bad;

            public List<object> Vector(double[] v)
            {
                if (v == null || v.Length != 3) { Bad = true; return null; }
                foreach (double n in v)
                {
                    if (double.IsNaN(n) || double.IsInfinity(n) || Math.Abs(n) > MaxAbs) { Bad = true; return null; }
                }
                return new List<object> { Round3(v[0]), Round3(v[1]), Round3(v[2]) };
            }

            public List<object> Unit(double[] v)
            {
                if (Vector(v) == null) return null;
                double length = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
                if (!(length >= MinDirection)) { Bad = true; return null; }
                return new List<object> { Round3(v[0] / length), Round3(v[1] / length), Round3(v[2] / length) };
            }
        }

        /// <summary>No control characters, at most 64 characters (code points).</summary>
        public static string CleanName(string value)
        {
            if (value == null) return "";
            StringBuilder sb = new StringBuilder();
            int count = 0;
            for (int i = 0; i < value.Length && count < MaxNameChars; i++)
            {
                char c = value[i];
                if (c < 0x20 || c == 0x7f) continue;
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    sb.Append(c).Append(value[i + 1]);
                    i++;
                }
                else sb.Append(c);
                count++;
            }
            return sb.ToString();
        }

        /// <summary>The view3d object to answer, or null when there is no view to send.</summary>
        public static Dictionary<string, object> Encode(RavensightView3d view)
        {
            if (view == null || view.Camera == null) return null;
            Check check = new Check();
            RavensightCamera3d c = view.Camera;
            Dictionary<string, object> camera = new Dictionary<string, object>
            {
                { "position", check.Vector(c.Position) }, { "forward", check.Unit(c.Forward) }, { "up", check.Unit(c.Up) },
                { "obstructed", c.Obstructed }
            };
            if (c.Obstructed)
            {
                string by = CleanName(c.ObstructedBy);
                if (by.Length > 0) camera["obstructed_by"] = by;
            }
            Dictionary<string, object> output = new Dictionary<string, object> { { "camera", camera } };
            if (view.Player != null)
            {
                RavensightBody3d p = view.Player;
                string name = CleanName(p.Name);
                output["player"] = new Dictionary<string, object>
                {
                    { "name", name.Length > 0 ? name : "player" }, { "position", check.Vector(p.Position) },
                    { "velocity", check.Vector(p.Velocity) }, { "grounded", p.Grounded }, { "against_wall", p.AgainstWall }
                };
            }
            if (view.World != null)
            {
                List<object> min = check.Vector(view.World.Min);
                List<object> max = check.Vector(view.World.Max);
                if (min != null && max != null && (double)min[0] <= (double)max[0] && (double)min[1] <= (double)max[1] && (double)min[2] <= (double)max[2])
                {
                    output["world"] = new Dictionary<string, object> { { "min", min }, { "max", max } };
                }
            }
            output["game_paused"] = view.GamePaused;
            if (check.Bad) return null;
            if (Encoding.UTF8.GetByteCount(RavensightJson.Write(output)) > MaxBytes) return null;
            return output;
        }

        /// <summary>
        /// Reads the provider for a state request: its encoded view, or null when
        /// it has none, throws or gives something it cannot send.
        /// </summary>
        public static Dictionary<string, object> Answer(Func<RavensightView3d> provider)
        {
            try
            {
                return Encode(provider());
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
