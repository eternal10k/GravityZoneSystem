// =============================================================================
// DamageRelayer.cs
// =============================================================================
// Summary:
//   Bridges the gap between a hit-detection collider and the PlayerHealth
//   component when they live on different GameObjects. Many player characters
//   use child colliders as hitboxes; this component sits on those children and
//   forwards any incoming damage to the PlayerHealth on the root player object.
//
// Responsibilities:
//   - Expose a single RelayDamage(int) method that external damage sources can
//     call on the collider they hit.
//   - Look up PlayerHealth on the linked player root and invoke TakeDamage().
//
// Called by:
//   - Bullet.OnCollisionEnter()
//   - GuardBullet.OnCollisionEnter()
//   - SimpleBullet.OnCollisionEnter()
//   - DeathZone.OnTriggerStay()
//
// Calls:
//   - PlayerHealth.TakeDamage(int) on the player root object.
// =============================================================================

using UnityEngine;

// Relays damage from external sources to the PlayerHealth component on a linked player object.
// Used when the hit collider is not on the same GameObject as PlayerHealth (e.g. a hitbox child).
// RelayDamage() is called by Bullet, GuardBullet, SimpleBullet, DeathZone.
public class DamageRelayer : MonoBehaviour
{
    /// <summary>
    /// The root player GameObject that has PlayerHealth attached. Must be
    /// assigned in the Inspector. Typically the root of the player prefab,
    /// while this DamageRelayer lives on a child hitbox.
    /// </summary>
    public GameObject player;

    /// <summary>
    /// Forwards the given damage amount to PlayerHealth.TakeDamage() on the
    /// linked player root object. Does nothing if no PlayerHealth is found.
    ///
    /// Called by:
    ///   - Bullet.OnCollisionEnter()
    ///   - GuardBullet.OnCollisionEnter()
    ///   - SimpleBullet.OnCollisionEnter()
    ///   - DeathZone.OnTriggerStay()
    /// </summary>
    /// <param name="damageAmount">
    /// The integer amount of damage to relay. Passed through unchanged to
    /// PlayerHealth.TakeDamage().
    /// </param>
    public void RelayDamage(int damageAmount)
    {
        PlayerHealth dmgreceiver = player.GetComponent<PlayerHealth>();
        if (dmgreceiver != null)
        {
            dmgreceiver.TakeDamage(damageAmount);
        }
    }
}
