// =============================================================================
// MobDetector.cs
// =============================================================================
// Summary:
//   Provides two mob-detection routines based on a Physics.OverlapSphere that
//   both search within detectionDistance for "Mobs" tagged colliders:
//
//     DetectClosestMob() — combat targeting: finds the nearest mob to the skin
//       rotator, writes it to PlayerController.targettedMob, used during attacks.
//
//     DetectNearest()    — aim-blend targeting: finds the nearest mob to an
//       arbitrary origin (the aim transform), writes it to detectedMob, used by
//       CenterOfAim every frame for vertical aim blending.
//
//   The two methods are kept separate because they serve different callers with
//   different origins and different output fields.
//
// Responsibilities:
//   - Run OverlapSphere queries on the mob layer.
//   - Filter results by tag ("Mobs") and distance.
//   - Write results to output fields consumed by PlayerController and CenterOfAim.
//
// Called by:
//   - PlayerController.DetectnAttack()  → DetectClosestMob() on each attack input.
//   - CenterOfAim.Update()             → DetectNearest() every frame.
//
// Calls:
//   - Physics.OverlapSphere()
//   - PlayerController.targettedMob  (written in DetectClosestMob)
// =============================================================================

using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem.XR.Haptics;

// Detects nearby enemies using an overlap sphere and sets the targeted mob on PlayerController.
// DetectClosestMob() is called by PlayerController.DetectnAttack() on each attack input.
// DetectNearest() is called by CenterOfAim.Update() each frame for vertical aim blending.
public class MobDetector : MonoBehaviour
{
    // -------------------------------------------------------------------------
    // Inspector-Configured Parameters
    // -------------------------------------------------------------------------

    [Header("Detection Parameters")]

    /// <summary>
    /// Radius in Unity units of the overlap sphere used for detection in both
    /// methods. Also doubles as the maximum valid target distance.
    /// Drawn as a gizmo sphere in the Scene view when the object is selected.
    /// </summary>
    public float detectionDistance = 10f;

    /// <summary>
    /// Physics layer mask for the mob colliders. Only colliders on these layers
    /// are considered by OverlapSphere — keeps non-enemy geometry out of results.
    /// </summary>
    public LayerMask mobLayer;

    /// <summary>
    /// Layer mask for obstacle geometry. Reserved for future line-of-sight
    /// checks (currently not used in queries).
    /// </summary>
    public LayerMask obstacleLayer;

    /// <summary>
    /// Camera used for AimCamera-relative queries. Currently reserved for future
    /// screen-space targeting refinement; not used in the overlap logic.
    /// </summary>
    public Camera AimCamera;

    // -------------------------------------------------------------------------
    // Cached Components
    // -------------------------------------------------------------------------

    /// <summary>
    /// Reference to the PlayerController on the same GameObject. Used by
    /// DetectClosestMob() to write the result to targettedMob. Resolved in Awake.
    /// </summary>
    PlayerController playerController = null;

    // -------------------------------------------------------------------------
    // Output Fields (read by other components)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Result written by DetectNearest(). Read every frame by CenterOfAim to
    /// compute the vertical aim-blend angle. Null when no mob is within range.
    /// </summary>
    public Transform detectedMob;

    /// <summary>
    /// Result written by DetectClosestMob(). Also cleared and reused as a
    /// temporary variable inside DetectNearest(). When DetectClosestMob finds a
    /// mob, it copies the reference to PlayerController.targettedMob as well.
    /// Null when no mob is within range.
    /// </summary>
    public GameObject targetMob = null;

    // -------------------------------------------------------------------------
    // Unity Lifecycle
    // -------------------------------------------------------------------------

    private void Awake()
    {
        playerController = GetComponent<PlayerController>();
    }

    // -------------------------------------------------------------------------
    // Detection Methods
    // -------------------------------------------------------------------------

    /// <summary>
    /// Finds the mob closest to skinRotator's position within detectionDistance
    /// and writes the result to PlayerController.targettedMob. The skin rotator
    /// is used as the origin so distance is measured from where the player model
    /// is actually facing rather than the character controller pivot.
    ///
    /// Called by PlayerController.DetectnAttack() on every attack input event.
    /// </summary>
    /// <param name="skinRotator">
    /// The skin mesh transform. Distance measurements originate from this point.
    /// </param>
    public void DetectClosestMob(Transform skinRotator)
    {
        Collider[] colliders = Physics.OverlapSphere(transform.position, detectionDistance, mobLayer);
        targetMob = null;
        float closestDistance = detectionDistance;

        foreach (Collider collider in colliders)
        {
            GameObject mob = collider.gameObject;

            if (mob.CompareTag("Mobs"))
            {
                Vector3 directionToMob = mob.transform.position - skinRotator.position;
                float distanceToMob = directionToMob.magnitude;

                // Keep only the closest mob within the allowed range
                if (distanceToMob <= detectionDistance && distanceToMob < closestDistance)
                {
                    closestDistance = distanceToMob;
                    targetMob = mob;
                }
            }
        }

        // Write the result to PlayerController so attack-rotation coroutines can use it
        if (targetMob != null)
        {
            playerController.targettedMob = targetMob.transform;
        }
    }

    /// <summary>
    /// Draws an editor gizmo wire sphere showing the detection radius when this
    /// GameObject is selected in the Scene view.
    /// </summary>
    private void OnDrawGizmosSelected()
    {
        Gizmos.color = Color.white;
        Gizmos.DrawWireSphere(transform.position, detectionDistance);
    }

    /// <summary>
    /// Finds the mob closest to the detector origin within detectionDistance and
    /// writes the result to detectedMob. Unlike DetectClosestMob, this does NOT
    /// write to PlayerController.targettedMob — it exists solely for CenterOfAim's
    /// per-frame vertical angle computation.
    ///
    /// Called by CenterOfAim.Update() every frame.
    /// </summary>
    /// <param name="detector">
    /// The aim origin transform (usually CenterOfAim's own transform). Distance
    /// measurements use this as the source point.
    /// </param>
    public void DetectNearest(Transform detector)
    {
        Collider[] colliders = Physics.OverlapSphere(transform.position, detectionDistance, mobLayer);

        // Clear both outputs before re-evaluating
        targetMob = null;
        detectedMob = null;

        float closestDistance = detectionDistance;

        foreach (Collider collider in colliders)
        {
            GameObject mob = collider.gameObject;

            if (mob.CompareTag("Mobs"))
            {
                Vector3 directionToMob = mob.transform.position - detector.position;
                float distanceToMob = directionToMob.magnitude;

                // Keep only the closest mob, using the detector position as origin
                if (distanceToMob <= detectionDistance && distanceToMob < closestDistance)
                {
                    closestDistance = distanceToMob;
                    detectedMob = mob.transform;
                }
            }
        }
    }
}
