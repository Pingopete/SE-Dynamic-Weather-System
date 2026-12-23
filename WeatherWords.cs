using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Sandbox.Game.World;
using VRageMath;

namespace WeatherSurfaces
{
    /// <summary>
    /// The ways of the compass at a place, as somebody who lives there has them: north is the way to the upper end of the line
    /// the sun goes round, and the sun comes up in the east.
    ///
    /// (Who faces north on one of the game's planets has that east on the LEFT hand. The game's sun goes round its planets the
    /// other way from the Earth's, and the model's map is laid out to match: see SunPath. The game shows no compass, so the
    /// sun is what a player can go by, and for the rest there are the words for the way one is looking: Side.)
    /// </summary>
    internal struct WeatherCompass
    {
        public Vector3 Up, East, North;

        private static readonly string[] Names = { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" };
        private static readonly string[] Sides = { "ahead", "ahead on the right", "to the right", "behind on the right", "behind you", "behind on the left", "to the left", "ahead on the left" };

        public WeatherCompass(Vector3 way, SunPath sun)
        {
            Up = Vector3.Normalize(way);
            Vector3 axis = (Vector3)sun.Axis, east = Vector3.Cross(Up, axis);
            // (At the sun's own pole every way is south: the way the model's map takes east there will do.)
            East = east.LengthSquared() > 1e-8f ? Vector3.Normalize(east) : Conditions.East(Up);
            North = Vector3.Cross(East, Up);
        }

        private static string Eighth(string[] of, double ahead, double right)
        {
            double turns = Math.Atan2(right, ahead) / (2.0 * Math.PI);
            return of[((int)Math.Round(turns * 8.0) % 8 + 8) % 8];
        }

        /// <summary>The name of the way that points along this, a direction in the world.</summary>
        public string Name(Vector3 along)
        {
            return Eighth(Names, Vector3.Dot(along, North), Vector3.Dot(along, East));
        }

        /// <summary>Which side of somebody who looks along `facing` that is. Empty if he looks straight up or down.</summary>
        public string Side(Vector3 along, Vector3 facing)
        {
            Vector3 ahead = facing - Up * Vector3.Dot(facing, Up);
            if (!(ahead.LengthSquared() > 0.02f))
                return string.Empty;
            return Eighth(Sides, Vector3.Dot(along, ahead), Vector3.Dot(along, Vector3.Cross(ahead, Up)));
        }
    }

    /// <summary>
    /// Says in plain words what the weather at a place is, from the conditions alone: what cloud there is, what falls, the
    /// wind, how high the cloud base is, how warm it is, and the nearest thing on its way. For the line in the menu, for
    /// /ws weather, and for trying the weather out without the game.
    ///
    /// It looks and never touches: nothing here changes the weather or is kept but the line last made for the menu.
    /// </summary>
    internal static class WeatherWords
    {
        private static CultureInfo Plain => CultureInfo.InvariantCulture;

        // ---- a place by itself --------------------------------------------------------------------------------------

        /// <summary>
        /// The weather at a place by itself. `ground`: how high the place stands over the planet's low ground; `depth`: the weather
        /// depth; both metres. Any thread.
        ///
        /// What is said of showers and thunder is what there is of them about (CellOdds), since the conditions do not know where the
        /// single ones stand. Round the camera, where the cells themselves are known, they are asked: whether a shower is over the
        /// place, and how often it thunders within hearing.
        /// </summary>
        public static string Place(ref Condition c, float ground, float depth, ref WeatherCompass compass)
        {
            ground = Math.Max(ground, 0f);
            CellOdds odds = CellOdds.Of(ref c, depth);
            var text = new StringBuilder(Cloud(ref c, ground, depth, out bool below, out bool inCloud));

            bool known = CloudAsk.Knows(compass.Up);
            float shower = known && below && CloudAsk.Over(compass.Up, out CloudHere cells) ? cells.Shower : 0f;
            string falls = Falling(ref c, ref odds, below, shower);
            text.Append(", ").Append(falls.Length > 0 ? falls : "dry");
            // (In the new weather few cells become a storm. Where the single ones are not known, thunder is told only where there is as likely as not one within hearing.)
            float heard = known ? 0f : odds.Storms * MathHelper.Pi * KindLimit.Hearing * KindLimit.Hearing;
            float flashes = known ? CloudAsk.Flashes(compass.Up, KindLimit.Hearing * depth) : heard >= 0.5f || !WeatherMap.ShowsNew ? heard * odds.Flashes : 0f;
            if (flashes >= KindLimit.Frequent)
                text.Append(", thunder again and again");
            else if (flashes >= 0.1f)
                text.Append(", thunder now and then");
            if (c.Dust >= KindLimit.Dust)
                text.Append(c.Dust >= 0.5f ? ", a dust storm" : ", dust in the air");
            text.Append(", ").Append(Wind(ref c, ref compass));

            // (Where there is hardly a cloud, how high its base is tells nobody anything.)
            if (c.Low >= KindLimit.Scattered && !inCloud)
                text.Append(below ? "; base " + Metres(c.Base - ground) : "; its top " + Metres(ground - WeatherKinds.SheetTop(ref c)) + " below you");
            int degrees = (int)Math.Round(c.Air - 65f * ground / Math.Max(depth, 1f));
            text.Append("; ").Append(degrees.ToString(Plain)).Append(Math.Abs(degrees) == 1 ? " degree" : " degrees");
            return text.ToString();
        }

        // What the sky is like. `below`: the place is under the top of the low cloud, as places are unless they are high up; `inCloud`: it stands in it.
        private static string Cloud(ref Condition c, float ground, float depth, out bool below, out bool inCloud)
        {
            float low = MathHelper.Clamp(c.Low, 0f, 1f), hides = WeatherKinds.HighHides(ref c, depth);
            below = ground < WeatherKinds.SheetTop(ref c) + 0.01f * depth;
            inCloud = false;
            string high = hides < 0.3f ? string.Empty : hides < KindLimit.Overcast ? " under high cloud" : " under a closed high sheet";
            if (!below && low >= KindLimit.Scattered)
                return "Above " + (low < KindLimit.Broken ? "scattered" : low < KindLimit.Overcast ? "broken" : "closed") + " low cloud" + high;

            if (low >= KindLimit.Scattered && c.Base - ground < KindLimit.FogBase * depth)
            {
                inCloud = true;
                bool hill = ground > 0.05f * depth;
                return low >= KindLimit.Overcast ? (hill ? "In the cloud" : "Fog") : low >= KindLimit.Broken ? (hill ? "Mostly in the cloud" : "Fog with gaps in it") : (hill ? "In and out of the cloud" : "Banks of fog") + high;
            }

            if (low < KindLimit.Scattered)
            {
                string few = low < 0.02f ? string.Empty : ", hardly a cloud";
                return hides < KindLimit.Scattered ? "Clear" + few : hides < KindLimit.Broken ? "Clear but for some high cloud" : hides < KindLimit.Overcast ? "High cloud over most of the sky" : "Overcast with high cloud";
            }

            bool full = low >= KindLimit.Overcast;
            string amount = low < KindLimit.Broken ? "Scattered" : full ? "Overcast" : "Broken";
            if (c.Layered >= 0.5f)
            {
                string kind = c.Deck >= 0.3f * depth || c.Steady > 0.05f && WeatherMap.ShowsNew ? "deep layer of cloud" : "low sheet of cloud";
                return full ? "Overcast, a " + kind : low < KindLimit.Broken ? "Patches of a " + kind + high : "A broken " + kind + high;
            }

            if (c.Open <= -0.4f)
                return full ? "Overcast, low cloud in closed cells" : amount + " low cloud in closed cells" + high;
            if (c.Open >= 0.4f && !full)
                return "Open rings of cloud with clear air inside them" + high;

            string size = Size(ref c, depth);
            if (c.Rows >= 0.5f && !full)
                return (low < KindLimit.Broken ? char.ToUpperInvariant(size[0]) + size.Substring(1) : "Broken " + size) + " in rows along the wind" + high;
            return full ? "Overcast, " + size + " run together" : amount + " " + size + high;
        }

        // How tall the heaps stand, by the larger of the ordinary ones.
        private static string Size(ref Condition c, float depth)
        {
            float tall = CellOdds.Ordinary(ref c, depth);
            return tall < 0.15f ? "low heaps" : tall < 0.3f ? "heaps" : tall < 0.55f ? "tall heaps" : "towers";
        }

        // What falls at the place or about it. Empty: nothing. `shower`: how hard it rains out of a cell over the very place, where that is known.
        private static string Falling(ref Condition c, ref CellOdds odds, bool below, float shower)
        {
            bool snow = c.Snow >= KindLimit.Snow, sleet = !snow && c.Snow >= 0.15f;
            string kind = snow ? "snow" : sleet ? "sleet" : "rain", even = string.Empty;
            if (below && c.Steady >= KindLimit.Steady)
                even = (c.Steady < 0.2f ? "light " : c.Steady >= 0.55f ? "heavy " : snow ? string.Empty : "steady ") + kind;
            else if (below && c.Drizzle >= KindLimit.Drizzle)
                even = snow ? "fine snow" : "drizzle";

            string showers = odds.Rain < 0.003f ? string.Empty
                : (odds.Rain < 0.02f ? "a few " : string.Empty) + (snow ? "snow showers" : sleet ? "sleet showers" : "showers") + (odds.Rain < 0.1f ? " about" : " all round");
            if (shower >= KindLimit.Shower)
                showers = (shower >= 0.6f ? "a hard " : "a ") + (snow ? "snow shower" : sleet ? "sleet shower" : "shower") + " here";
            return even.Length == 0 ? showers : showers.Length == 0 ? even : even + " with " + showers;
        }

        // The wind as it is near the ground, and where it comes from. (The conditions have it at cloud height; on the ground there is about half of it: Sky.SurfaceShare.)
        private static string Wind(ref Condition c, ref WeatherCompass compass)
        {
            Vector3 blows = Conditions.Along(compass.Up, c.WindE, c.WindN);
            float speed = blows.Length() * Sky.SurfaceShare(2f);
            if (speed < 1f)
                return "calm";
            string from = compass.Name(-blows);
            if (speed >= 21f)
                return speed < 28f ? from + " gale" : from + " storm wind";
            return (speed < 3.5f ? "light " : speed < 8f ? "moderate " : speed < 14f ? "fresh " : "strong ") + from + " wind";
        }

        // A height or a distance as one would say it.
        private static string Metres(float metres)
        {
            double step = metres < 300f ? 10.0 : metres < 2000f ? 50.0 : 100.0;
            return (Math.Round(Math.Max(metres, 0f) / step) * step).ToString("#,0", Plain) + " m";
        }

        private static string Kilometres(float metres)
        {
            return (metres / 1000f).ToString(metres < 5000f ? "0.0" : "#,0", Plain) + " km";
        }

        // ---- what is near, and whether it is coming -------------------------------------------------------------------
        //
        // The country round the place is looked at on a square of places, as far off as a thing matters to somebody there: six
        // weather depths, or half the planet's radius if that is less (30 km on the stock planet). In it the nearest of each
        // of a few things is looked for: thunderstorms, a front, rain or snow, a dust storm, the middle of a low.

        private const int Half = 12, Side = Half * 2 + 1;

        private struct Spot
        {
            public Condition Air;
            public Vector3 Way;                 // out from the planet's middle
            public Vector3 Blows, Outward;      // the wind, and the way on from the one who looks, both as ways in the world
            public float Far;                   // metres from him
            public bool In;
        }

        private sealed class Near
        {
            public string What;
            public float Far, Coming;           // metres off (0: it is here, and What says all there is to say), and how fast it comes nearer (m/s)
            public Vector3 Along;               // the way to it from the one who looks
            public bool Stands;                 // it is told without saying whether it comes
        }

        /// <summary>The things worth telling that are near a place and not yet there, the most telling first. `most`: no more than this many. `ground`, `survey`: as in Say.</summary>
        private static List<Near> Around(ConditionsView now, ref WeatherCompass compass, float ground, GroundSurvey survey, int most)
        {
            var found = new List<Near>();
            float depth = now.Depth, radius = now.LowGround, reach = Math.Min(6f * depth, 0.5f * radius), apart = reach / Half;
            if (!(reach > 0f))
                return found;

            var spots = new Spot[Side * Side];
            for (int j = 0; j < Side; j++)
                for (int i = 0; i < Side; i++)
                {
                    float east = (i - Half) * apart, north = (j - Half) * apart, far = (float)Math.Sqrt(east * east + north * north);
                    ref Spot spot = ref spots[i + j * Side];
                    Vector3 along = far > 0f ? (compass.East * east + compass.North * north) / far : compass.North;
                    float angle = far / radius, cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                    Vector3 way = spot.Way = compass.Up * cos + along * sin;
                    spot.Far = far;
                    spot.In = far <= reach * 1.001f;
                    spot.Outward = along * cos - compass.Up * sin;
                    spot.Air = now.At(way);
                    spot.Blows = Conditions.Along(way, spot.Air.WindE, spot.Air.WindN);
                }

            // What stands over ground so high over the place is most often there because of it, and does not go with the wind.
            float hills = survey != null ? ground + 0.12f * depth : float.MaxValue;
            Condition here = spots[Half + Half * Side].Air;
            if (CloudAsk.Knows(compass.Up))
                StormNear(found, compass.Up, reach, radius);
            else if (WeatherMap.ShowsNew)
                Put(found, spots, Storming(spots, depth, apart), c => "thunderstorms", ref compass, survey, hills);
            else if (!Towering(ref here, depth))
                Put(found, spots, Nearest(spots, c => Towering(ref c, depth)), c => "thunderstorms", ref compass, survey, hills);
            Front(found, spots, ref compass, apart);
            if (here.Steady < KindLimit.Steady)
                Put(found, spots, Nearest(spots, c => c.Steady >= KindLimit.Steady), c => c.Snow >= KindLimit.Snow ? "snow" : "steady rain", ref compass, survey, hills);
            if (here.Dust < KindLimit.Dust)
                Put(found, spots, Nearest(spots, c => c.Dust >= 0.35f), c => "a dust storm", ref compass, null, hills);
            LowMiddle(found, spots, ref compass, apart);
            if (found.Count > most)
                found.RemoveRange(most, found.Count - most);
            return found;
        }

        // The nearest storm, where the cells themselves are known: how far off its edge is, and how fast it comes nearer. One that has only begun to flash is not told.
        private static void StormNear(List<Near> into, Vector3 way, float reach, float radius)
        {
            var storms = new Storm[64];
            int nearest = -1, count = CloudAsk.Storms(way, reach, storms);
            float best = 0f;
            for (int n = 0; n < count; n++)
            {
                float far = Math.Max((storms[n].Way - way).Length() * radius - storms[n].Radius, 0f);
                if (storms[n].Charge < 0.1f || nearest >= 0 && far >= best)
                    continue;
                nearest = n;
                best = far;
            }

            if (nearest < 0)
                return;
            Vector3 to = storms[nearest].Way - way, along = to - way * Vector3.Dot(to, way);
            along = along.LengthSquared() > 1e-12f ? Vector3.Normalize(along) : Conditions.North(way);
            into.Add(new Near { What = best > 0f ? "a thunderstorm" : "a thunderstorm right here", Far = best, Along = along, Coming = -Vector3.Dot(storms[nearest].Moves, along) });
        }

        // The nearest of the places where something is so (-1: there is none).
        private static int Nearest(Spot[] spots, Func<Condition, bool> holds)
        {
            int best = -1;
            for (int n = 0; n < spots.Length; n++)
                if (spots[n].In && (best < 0 || spots[n].Far < spots[best].Far) && holds(spots[n].Air))
                    best = n;
            return best;
        }

        // What is at that place, as something that goes with the wind there, unless the ground it is over is higher than `hills`.
        private static void Put(List<Near> into, Spot[] spots, int at, Func<Condition, string> what, ref WeatherCompass compass, GroundSurvey survey, float hills)
        {
            if (at < 0)
                return;
            bool stays = survey != null && survey.At(spots[at].Way).Height > hills;
            into.Add(new Near
            {
                What = what(spots[at].Air) + (stays ? " over high ground" : string.Empty), Far = spots[at].Far, Along = Bearing(ref spots[at], ref compass),
                Coming = -Vector3.Dot(spots[at].Blows, spots[at].Outward), Stands = stays
            });
        }

        private static Vector3 Bearing(ref Spot spot, ref WeatherCompass compass)
        {
            Vector3 along = spot.Outward - compass.Up * Vector3.Dot(spot.Outward, compass.Up);
            return along.LengthSquared() > 1e-8f ? Vector3.Normalize(along) : compass.North;
        }

        // Whether cells grow here that make lightning: by the one large cell in twenty that is strongest. (Asked at six hundred places at once, so it is a quicker question than CellOdds.Of. The old weather goes by it.)
        private static bool Towering(ref Condition c, float depth)
        {
            return c.Low > 0.05f && CellOdds.Charged(ref c, depth) > 0.1f;
        }

        // About how far off the nearest storm is, where the single ones are not known (-1: too far, or it is about the place itself and told with that): from the place outward, the spot up to which there is as likely as not one of them.
        // (It named the nearest air in which a storm could grow. In hot, wet country that is everywhere, and few cells become one: so it told of storms at nearly every place when there were two or three on the planet.)
        private static int Storming(Spot[] spots, float depth, float apart)
        {
            var order = new List<int>();
            for (int n = 0; n < spots.Length; n++)
                if (spots[n].In)
                    order.Add(n);
            order.Sort((a, b) => spots[a].Far.CompareTo(spots[b].Far));
            float sum = 0f, each = apart * apart / (depth * depth);
            foreach (int n in order)
            {
                ref Condition c = ref spots[n].Air;
                if (c.Low <= 0.05f || CellOdds.Charged(ref c, depth) <= 0f)
                    continue;       // (the quick question first)
                sum += CellOdds.Of(ref c, depth).Storms * each;
                if (sum >= 0.7f)
                    return spots[n].Far < KindLimit.Hearing * depth ? -1 : n;
            }

            return -1;
        }

        // A front: where the air changes by so many degrees over two weather depths, and is lifted along that line: the wind runs together there, or a
        // deep sheet of cloud lies over it. (The change alone will not do: the edge of a desert has one as well.) It goes with the wind across it, and is named by the air that it brings.
        private const float FrontDegrees = 4f, FrontMeets = 1.5f;
        private const int FrontWide = 2;        // spots to each side that the change is taken over: half a depth apart, as far as they are on a planet that is not tiny

        private static void Front(List<Near> into, Spot[] spots, ref WeatherCompass compass, float apart)
        {
            int best = -1;
            Vector3 over = Vector3.Zero;
            for (int j = FrontWide; j < Side - FrontWide; j++)
                for (int i = FrontWide; i < Side - FrontWide; i++)
                {
                    int at = i + j * Side, east = at + FrontWide, west = at - FrontWide, north = at + FrontWide * Side, south = at - FrontWide * Side;
                    if (!spots[at].In || best >= 0 && spots[at].Far >= spots[best].Far)
                        continue;
                    float acrossE = spots[east].Air.Air - spots[west].Air.Air, acrossN = spots[north].Air.Air - spots[south].Air.Air;
                    float change = (float)Math.Sqrt(acrossE * acrossE + acrossN * acrossN);
                    if (change < FrontDegrees)
                        continue;
                    Vector3 warmer = (compass.East * acrossE + compass.North * acrossN) / change;
                    // How hard the wind runs together across that line, m/s over the same stretch.
                    float eastward = Vector3.Dot(spots[east].Blows - spots[west].Blows, warmer), northward = Vector3.Dot(spots[north].Blows - spots[south].Blows, warmer);
                    float meets = -(eastward * acrossE + northward * acrossN) / change;
                    if (meets < FrontMeets && (spots[at].Air.Low < 0.7f || spots[at].Air.Layered < 0.4f))
                        continue;
                    best = at;
                    over = warmer;
                }

            if (best < 0)
                return;
            float brings = Vector3.Dot(spots[best].Blows, over);        // (over nought: the cold air is coming on)
            string what = brings > 1f ? "cold front" : brings < -1f ? "warm front" : "standing front";
            if (spots[best].Far < 0.75f * apart)
                into.Add(new Near { What = "a " + what + " is going over" });
            else
                into.Add(new Near { What = what, Far = spots[best].Far, Along = Bearing(ref spots[best], ref compass), Coming = -brings * Vector3.Dot(over, spots[best].Outward) });
        }

        // The middle of a low: the lowest pressure round about, if it is lower than it is here and than at the edge of what is looked at.
        private static void LowMiddle(List<Near> into, Spot[] spots, ref WeatherCompass compass, float apart)
        {
            int best = -1;
            float least = float.MaxValue, most = float.MinValue;
            for (int n = 0; n < spots.Length; n++)
            {
                if (!spots[n].In)
                    continue;
                most = Math.Max(most, spots[n].Air.Press);
                if (spots[n].Air.Press < least)
                {
                    least = spots[n].Air.Press;
                    best = n;
                }
            }

            int i = best % Side - Half, j = best / Side - Half;
            if (best < 0 || i * i + j * j > (Half - 1) * (Half - 1) || least > -0.3f || most - least < 0.3f)
                return;
            if (spots[best].Far < 1.5f * apart)
                into.Add(new Near { What = "the middle of a low is over the place" });
            else
                into.Add(new Near { What = "the middle of a low", Far = spots[best].Far, Along = Bearing(ref spots[best], ref compass), Stands = true });
        }

        private static string Tell(Near near, ref WeatherCompass compass, Vector3 facing, double rate)
        {
            if (near.Far <= 0f)
                return near.What;
            string side = compass.Side(near.Along, facing);
            string text = near.What + " " + Kilometres(near.Far) + " to the " + compass.Name(near.Along) + (side.Length > 0 ? " (" + side + ")" : string.Empty);
            if (near.Stands)
                return text;
            if (near.Coming <= 1.5f)
                return text + (near.Coming < -1.5f ? ", going away" : ", hardly moving");
            // (In the player's own minutes: the weather's clock runs `rate` times as fast, or not at all.)
            double minutes = rate > 1e-3 ? near.Far / near.Coming / rate / 60.0 : 0.0;
            return text + ", nearing" + (minutes > 0.0 && minutes < 600.0 ? ", here in about " + (minutes < 1.0 ? "a minute" : minutes < 90.0 ? Math.Round(minutes < 10.0 ? minutes : Math.Round(minutes / 5.0) * 5.0).ToString("0", Plain) + " min" : Math.Round(minutes / 60.0).ToString("0", Plain) + " h") : string.Empty);
        }

        /// <summary>
        /// The weather at a place, with the nearest things on their way. `way`: out from the planet's middle; `ground`: how high the
        /// place stands over the low ground, metres; `survey`: what the planet's ground is like (null: not known); `facing`: which way
        /// somebody there is looking (Zero: nobody is); `most`: how many of the things near by to name at the most. Any thread.
        /// (With things near by it looks at some six hundred places, which takes the best part of a millisecond.)
        /// </summary>
        public static string Say(ConditionsView now, Vector3 way, float ground, GroundSurvey survey, SunPath sun, Vector3 facing, int most)
        {
            if (!now.Weather)
                return "No weather";
            var compass = new WeatherCompass(way, sun);
            Condition here = now.At(way);
            string text = Place(ref here, ground, now.Depth, ref compass);
            if (most <= 0)
                return text;
            foreach (Near near in Around(now, ref compass, ground, survey, most))
                text += "; " + Tell(near, ref compass, facing, now.Rate);
            return text;
        }

        // ---- where the camera is ------------------------------------------------------------------------------------

        /// <summary>The weather where the camera is, or why there is none to tell of. Game thread. `most`: as in Say.</summary>
        public static string Here(int most)
        {
            if (!Find(out ConditionsView now, out Vector3 way, out float ground, out float over, out string why))
                return why;
            using (now)
                return (over > now.Ceiling ? "Under you: " : string.Empty) + Say(now, way, ground, GroundSurvey.Of(now.Key), Planets.Now.Path, MySector.MainCamera.ForwardVector, most);
        }

        /// <summary>
        /// Why there is no weather to tell of at the camera's place, or null if there may be some. At a body without air and in open space there is
        /// none, whatever the planet near by has, and what is said is the planet record's one answer to that. (From above a planet's air, with nothing
        /// else near, the weather under one is told.)
        /// </summary>
        internal static string WhyNone(PlanetFrame frame)
        {
            if (frame.Sky != null && frame.Bare == null)
                return null;
            string noAir = Planets.NoAirSays();
            return noAir.Length > 0 ? noAir : "There is no planet with air here.";
        }

        // The conditions and the place of the camera on the planet. False: there is no weather there, and `why`.
        private static bool Find(out ConditionsView now, out Vector3 way, out float ground, out float over, out string why)
        {
            now = null;
            way = Vector3.Up;
            ground = over = 0f;
            PlanetFrame frame = Planets.Now;
            why = MySector.MainCamera == null ? "There is no planet with air here." : WhyNone(frame);
            if (why != null)
                return false;

            now = Conditions.Take();
            if (!now.Weather || now.Key != frame.Sky.Key)
            {
                now.Dispose();
                now = null;
                why = WeatherMap.Running ? "The weather of this planet has not begun yet." : "The weather model is off.";
                return false;
            }

            Vector3D off = MySector.MainCamera.Position - frame.Sky.Centre;
            double far = off.Length();
            way = (Vector3)(off / Math.Max(far, 1.0));
            over = (float)(far - now.LowGround);
            // (The ground under the camera itself where it stands on this planet, and elsewhere the survey's, which is an average over most of a kilometre.)
            GroundSurvey survey = GroundSurvey.Of(now.Key);
            ground = frame.OnSkyPlanet ? over - WeatherState.OverGround : survey != null ? survey.At(way).Height : 0f;
            return true;
        }

        private static string _line = string.Empty;
        private static long _lineAt;

        /// <summary>The same for the line in the menu: worked out again every half second and no oftener, and broken into lines that fit. Game thread.</summary>
        public static string Line()
        {
            long ticks = Stopwatch.GetTimestamp();
            if (_line.Length > 0 && ticks - _lineAt < Stopwatch.Frequency / 2)
                return _line;
            _lineAt = ticks;
            try
            {
                string text = Here(2), noAir = Planets.NoAirSays();
                _line = Wrapped(text.StartsWith("Under you", StringComparison.Ordinal) ? (noAir.Length > 0 ? noAir + " " : noAir) + text : text == noAir ? text : "Here: " + text, 118);
            }
            catch (Exception ex)
            {
                // (It is a line of text. The menu goes on without it, and the log has why, once.)
                if (!_failed)
                    Plugin.Log("The weather in words: " + ex);
                _failed = true;
                _line = "Here: could not be told (see the game log).";
            }

            return _line;
        }

        private static bool _failed;

        /// <summary>The text broken into lines of no more than so many letters, at the blanks between its words.</summary>
        internal static string Wrapped(string text, int wide)
        {
            var lines = new StringBuilder();
            int length = 0;
            foreach (string word in text.Split(' '))
            {
                if (length > 0 && length + 1 + word.Length > wide)
                {
                    lines.Append('\n');
                    length = 0;
                }
                else if (length > 0)
                {
                    lines.Append(' ');
                    length++;
                }

                lines.Append(word);
                length += word.Length;
            }

            return lines.ToString();
        }

        /// <summary>For /ws weather: the words, what kind of weather that is counted as, and, if they are asked for, the numbers behind it. Game thread.</summary>
        public static string[] Report(bool numbers)
        {
            if (!Find(out ConditionsView now, out Vector3 way, out float ground, out float over, out string why))
                return new[] { why };
            using (now)
            {
                var said = new List<string> { (over > now.Ceiling ? "Under you: " : string.Empty) + Say(now, way, ground, GroundSurvey.Of(now.Key), Planets.Now.Path, MySector.MainCamera.ForwardVector, 4) + "." };
                Condition c = now.At(way);
                CellOdds odds = CellOdds.Of(ref c, now.Depth);
                // (By the middling lot: what it is like here as a rule, with a storm or a shower counted only where there are more with one than without.)
                var lots = new WeatherLots { Cloud = 0.5f, Shower = 0.5f, Storm = 0.5f };
                WeatherMoment moment = WeatherKinds.At(ref c, ref odds, ground, now.Depth, ref lots);
                if (CloudAsk.Knows(way) && CloudAsk.Over(way, out CloudHere cells))
                {
                    // (Here the cells themselves are known.)
                    moment.Shower = cells.Shower >= KindLimit.Shower && ground < WeatherKinds.SheetTop(ref c) + 0.01f * now.Depth;
                    moment.Flashes = CloudAsk.Flashes(way, KindLimit.Hearing * now.Depth);
                }

                var hour = new HourTally();
                hour.Add(ref moment, 3600f);
                said.Add("Counted as: " + WeatherKinds.Names[(int)hour.Kind()] + ". Cloud hides " + Math.Round(moment.Cover * 100f).ToString("0", Plain) + "% of the sky; "
                    + (odds.Rain > 0.0005f ? "one place in " + Math.Round(1f / odds.Rain).ToString("#,0", Plain) + " has a shower" : "no showers about") + "; storms within hearing: " + (odds.Storms * MathHelper.Pi * KindLimit.Hearing * KindLimit.Hearing).ToString("0.0", Plain) + ".");
                if (numbers)
                    said.Add(Numbers(ref c, now));
                return said.ToArray();
            }
        }

        private static unsafe string Numbers(ref Condition c, ConditionsView now)
        {
            var text = new StringBuilder("Weather " + Metres(now.Depth) + " deep, its clock at " + (now.Clock / 3600.0).ToString("0.00", Plain) + " h;");
            Condition of = c;
            for (int n = 0; n < Condition.Numbers; n++)
                text.Append(' ').Append(ConditionField.All[n].Name).Append('=').Append(((float*)&of)[n].ToString(ConditionField.All[n].Metres ? "0" : "0.00", Plain));
            return text.ToString();
        }
    }
}
