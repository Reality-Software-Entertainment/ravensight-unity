using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealitySE
{
    /// <summary>
    /// The game's 3D view for a Ravensight playtest (PAUSE_HOOK_CONTRACT.md
    /// section 9). While the playtest pause hook is connected
    /// (<see cref="RavensightPlaytestTime"/>), the runner that launched the game
    /// can read where the camera is and faces, whether it is inside solid
    /// geometry, the player's place, velocity and footing, and how far the
    /// level reaches, to find a player stuck or fallen out of the world, a
    /// camera inside a wall or upside down, and moves that make no progress.
    /// Only that local runner reads it; nothing is sent to Ravensight.
    ///
    /// By default it reads <c>Camera.main</c> and the object tagged
    /// <c>Player</c> (its <c>CharacterController</c>, else its
    /// <c>Rigidbody</c>). A game with another camera rig or player sets
    /// <see cref="Provider"/>; a game that wants none sets <see cref="Enabled"/>
    /// false. Both before the first scene loads.
    /// </summary>
    public static class RavensightPlaytestView
    {
        /// <summary>Set false to keep the pause hook but offer no 3D view.</summary>
        public static bool Enabled = true;

        /// <summary>
        /// The game's own view, read on the main thread when the runner asks.
        /// Return null when there is no 3D view right now. Unset, the SDK reads
        /// the engine (<see cref="ReadEngine"/>).
        /// </summary>
        public static Func<RavensightView3d> Provider;

        /// <summary>Colliders the world bounds read at most, once per scene load.</summary>
        public const int MaxWorldColliders = 4096;
        private const float GroundProbe = 0.1f;

        private static readonly Collider[] Overlaps = new Collider[16];
        private static readonly RaycastHit[] Hits = new RaycastHit[8];
        private static bool _boundsRead;
        private static RavensightBounds3d _bounds;
        private static bool _listening;
        // A wall blocked the player's controller since the runner last read the view.
        private static bool _wallSinceRead;
        private static GameObject _sampled;

        /// <summary>
        /// Each frame while the hook runs: whether the player's controller was
        /// blocked by a wall. Kept until the next read, because the flags only
        /// describe the latest move and the runner reads after the input ends.
        /// </summary>
        internal static void Sample()
        {
            if (!Enabled || Provider != null || _wallSinceRead) return;
            if (_sampled == null) _sampled = FindPlayer();
            if (_sampled == null) return;
            CharacterController cc = _sampled.GetComponent<CharacterController>();
            if (cc != null && (cc.collisionFlags & CollisionFlags.Sides) != 0) _wallSinceRead = true;
        }

        /// <summary>The view the hook answers: the game's provider, else the engine read.</summary>
        internal static RavensightView3d Read(RavensightTimeCore core)
        {
            Func<RavensightView3d> provider = Provider;
            bool wall = _wallSinceRead;
            _wallSinceRead = false;
            if (provider != null) return provider();
            RavensightView3d view = ReadEngine(core != null && core.Paused);
            if (view != null && view.Player != null && wall) view.Player.AgainstWall = true;
            return view;
        }

        /// <summary>
        /// The view from the engine: <c>Camera.main</c>, the <c>Player</c> tagged
        /// object and the static colliders of the loaded scenes. Null without a
        /// main camera.
        /// </summary>
        public static RavensightView3d ReadEngine(bool heldByPlaytest)
        {
            Camera cam = Camera.main;
            if (cam == null) return null;
            Transform ct = cam.transform;
            GameObject player = FindPlayer();
            RavensightView3d view = new RavensightView3d
            {
                Camera = new RavensightCamera3d { Position = V(ct.position), Forward = V(ct.forward), Up = V(ct.up) },
                // The game's own pause: a stopped clock this hook does not hold.
                GamePaused = Time.timeScale <= 0f && !heldByPlaytest
            };
            int n = Physics.OverlapSphereNonAlloc(ct.position, Mathf.Max(cam.nearClipPlane, 0.01f), Overlaps, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Transform hit = Overlaps[i].transform;
                // What the camera rides on, and the player, are not walls.
                if (ct.IsChildOf(hit) || (player != null && hit.IsChildOf(player.transform))) continue;
                view.Camera.Obstructed = true;
                view.Camera.ObstructedBy = Overlaps[i].name;
                break;
            }
            if (player != null) view.Player = Body(player);
            view.World = WorldBounds();
            return view;
        }

        private static GameObject FindPlayer()
        {
            try { return GameObject.FindWithTag("Player"); }
            catch (UnityException) { return null; }
        }

        private static RavensightBody3d Body(GameObject player)
        {
            RavensightBody3d body = new RavensightBody3d { Name = player.name, Position = V(player.transform.position), Velocity = new double[] { 0, 0, 0 } };
            CharacterController cc = player.GetComponent<CharacterController>();
            if (cc != null)
            {
                body.Velocity = V(cc.velocity);
                body.Grounded = cc.isGrounded;
                body.AgainstWall = (cc.collisionFlags & CollisionFlags.Sides) != 0;
                return body;
            }
            Rigidbody rb = player.GetComponent<Rigidbody>();
            if (rb != null)
            {
#if UNITY_6000_0_OR_NEWER
                body.Velocity = V(rb.linearVelocity);
#else
                body.Velocity = V(rb.velocity);
#endif
                body.Grounded = OnGround(player);
            }
            return body;
        }

        /// <summary>A short probe down from the body's colliders, not counting the body itself.</summary>
        private static bool OnGround(GameObject player)
        {
            Collider own = player.GetComponentInChildren<Collider>();
            if (own == null) return false;
            Bounds b = own.bounds;
            int n = Physics.RaycastNonAlloc(b.center, Vector3.down, Hits, b.extents.y + GroundProbe, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (!Hits[i].transform.IsChildOf(player.transform)) return true;
            }
            return false;
        }

        /// <summary>The bounds of the static, solid, non trigger colliders of the loaded scenes, read once per scene load.</summary>
        private static RavensightBounds3d WorldBounds()
        {
            if (!_listening)
            {
                _listening = true;
                SceneManager.sceneLoaded += (scene, mode) => _boundsRead = false;
                SceneManager.sceneUnloaded += scene => _boundsRead = false;
            }
            if (_boundsRead) return _bounds;
            _boundsRead = true;
            _bounds = null;
#if UNITY_2022_2_OR_NEWER
            Collider[] all = UnityEngine.Object.FindObjectsByType<Collider>(FindObjectsSortMode.None);
#else
            Collider[] all = UnityEngine.Object.FindObjectsOfType<Collider>();
#endif
            bool any = false;
            Bounds box = new Bounds();
            int seen = 0;
            foreach (Collider c in all)
            {
                if (++seen > MaxWorldColliders) break;
                if (c == null || !c.enabled || c.isTrigger || c is CharacterController || c.attachedRigidbody != null || !c.gameObject.activeInHierarchy) continue;
                if (!any) { box = c.bounds; any = true; }
                else box.Encapsulate(c.bounds);
            }
            if (any) _bounds = new RavensightBounds3d { Min = V(box.min), Max = V(box.max) };
            return _bounds;
        }

        private static double[] V(Vector3 v)
        {
            return new double[] { v.x, v.y, v.z };
        }
    }
}
