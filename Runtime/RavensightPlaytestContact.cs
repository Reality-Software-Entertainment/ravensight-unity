using UnityEngine;

namespace RealitySE
{
    /// <summary>
    /// Added by the SDK, only while a playtest's pause hook is connected, to the
    /// <c>Player</c> tagged object when it moves by a <c>Rigidbody</c>
    /// (<see cref="RavensightPlaytestView"/>). It notes a collision contact
    /// whose normal is within 45 degrees of level, against anything that is
    /// not another moving body, and the view holds that until the runner next
    /// reads it, as it does for a <c>CharacterController</c>'s side flags.
    /// It reads contacts only; it never moves or changes the body.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    public sealed class RavensightPlaytestContact : MonoBehaviour
    {
        private void OnCollisionEnter(Collision collision)
        {
            Note(collision);
        }

        private void OnCollisionStay(Collision collision)
        {
            Note(collision);
        }

        private void Note(Collision collision)
        {
            Rigidbody other = collision.rigidbody;
            // A crate the player pushes is not a wall that blocks it.
            if (other != null && !other.isKinematic) return;
            int n = collision.contactCount;
            for (int i = 0; i < n; i++)
            {
                Vector3 normal = collision.GetContact(i).normal;
                if (RavensightView3dWire.IsWallNormal(normal.x, normal.y, normal.z))
                {
                    RavensightPlaytestView.NoteWall(gameObject);
                    return;
                }
            }
        }
    }
}
