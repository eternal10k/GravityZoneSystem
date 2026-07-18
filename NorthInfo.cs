// =============================================================================
// NorthInfo.cs
// =============================================================================
// A trigger volume that redefines the player's "up" direction (gravity orientation)
// and optionally switches the active camera mode.
//
// Responsibilities:
//   - On player entry, determine the target orientation from this object's rotation.
//   - For gravity zones (isGravity == true): teleport the player to the zone center,
//     smoothly rotate them to the new orientation over 0.5 s, and freeze movement
//     during the transition via PlayerController.GravityFreeze().
//   - For orientation-only zones: update PlayerController flags without rotating.
//   - Switch between top-down and normal camera modes based on the istopdown flag.
//   - Self-destruct after triggering if onetime == true.
//
// Callers  : Unity physics system (OnTriggerEnter).
// Calls    : PlayerController.GravityFreeze(), PlayerController.SetSlopeLimitForGravity(),
//            PlayerCameraModes.TopDown(), PlayerCameraModes.NormalMode().
// =============================================================================

using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Trigger zone that changes the player's gravity direction and/or camera mode.
// On player entry, smoothly rotates the player to the new orientation over 0.5s
// and locks movement via PlayerController.GravityFreeze().
// Calls PlayerCameraModes.TopDown() or NormalMode() based on istopdown flag.
public class NorthInfo : MonoBehaviour
{
    /// <summary>
    /// Target Euler rotation for the player.
    /// Read from this transform's world rotation in Start() so the designer sets it
    /// by rotating the zone object in the editor.
    /// </summary>
    public Vector3 North = Vector3.zero;   // Target euler rotation for the player; read from this transform on Start

    /// <summary>Maps to PlayerController.isUpsideDown — true when gravity points upward.</summary>
    public bool upsideDown;                // Sets PlayerController.isUpsideDown

    /// <summary>Maps to PlayerController.isSideways — true when gravity points sideways.</summary>
    public bool sideways;                  // Sets PlayerController.isSideways

    /// <summary>
    /// When true this is a full gravity-change zone: the player is teleported to the
    /// zone center and rotated. When false only the orientation flags are updated.
    /// </summary>
    public bool isGravity = false;         // If true, also teleports player to Center and freezes gravity

    /// <summary>When true, switches the camera to top-down mode on player entry.</summary>
    public bool istopdown = false;         // If true, switches to top-down camera mode

    PlayerCameraModes playerCameraModes;
    PlayerController playerController;
    PlayerHealth playerHealth;

    /// <summary>
    /// The "Center" child transform used as the teleport destination for gravity zones.
    /// Auto-created from the BoxCollider center if no child named "Center" exists.
    /// </summary>
    private Transform centerPoint;         // Child named "Center"; used to reposition player on gravity change

    /// <summary>
    /// When true, destroys this zone after triggering once.
    /// Prevents re-triggering if the player enters and exits rapidly.
    /// </summary>
    public bool onetime = false; // Used to prevent multiple triggers if player enters/exits rapidly

    /// <summary>AudioSource played when a gravity transition is triggered.</summary>
    public AudioSource gravitySource;


    void Start()
    {
        gravitySource = GetComponent<AudioSource>();
        // Capture this object's world rotation as the target player orientation
        North = transform.rotation.eulerAngles;
        centerPoint = transform.Find("Center");
        if (centerPoint == null)
        {
            // No explicit "Center" child: derive it from the BoxCollider's center offset
            BoxCollider box = GetComponent<BoxCollider>();
            centerPoint = new GameObject("Center").transform;
            centerPoint.SetParent(transform);
            centerPoint.localPosition = box.center;
        }
    }

    /// <summary>
    /// Fires when the player enters the trigger volume.
    /// For gravity zones, guards against re-triggering when the player's up direction
    /// already matches the target (prevents double-rotation on landing).
    /// Calls RotateToTarget() coroutine and PlayerController.GravityFreeze() for gravity zones.
    /// Always updates PlayerController orientation flags and camera mode.
    /// </summary>
    private void OnTriggerEnter(Collider collision)
    {
        if (collision.transform.tag == "Player")
        {
            // GetComponentInParent handles child colliders that don't have these components directly
            playerController = collision.GetComponentInParent<PlayerController>();
            playerCameraModes = collision.GetComponentInParent<PlayerCameraModes>();

            bool shouldContinue = false;
            if (!isGravity)
            {
                shouldContinue = true;
            }
            else
            {
                // For gravity zones: only trigger if the player's up doesn't already match
                Vector3 playerUp = playerController.transform.up;
                Vector3 northUp = Quaternion.Euler(North) * Vector3.up;

                if (Vector3.Angle(playerUp, northUp) > 1f)
                {
                    shouldContinue = true;
                }
            }

            if (shouldContinue)
            {
                if (isGravity && centerPoint != null)
                {
                    // Gravity zones: teleport to center, play audio, physically rotate player
                    var cc = playerController.GetComponent<CharacterController>();
                    if (cc != null) cc.enabled = false;
                    playerController.transform.position = centerPoint.position;
                    if (cc != null) cc.enabled = true;
                    if (gravitySource != null && !gravitySource.isPlaying && !onetime) { gravitySource.Play(); }
                    StartCoroutine(RotateToTarget(playerController.transform, Quaternion.Euler(North), 0.5f));
                    playerController.StartCoroutine(playerController.GravityFreeze(true));
                }

                // Always update orientation flags — no rotation for non-gravity zones
                playerController.tempNorth = North;
                playerController.isUpsideDown = upsideDown;
                playerController.isSideways = sideways;

                if (istopdown && !playerController.isTopDown) playerCameraModes.TopDown();
                else if (!istopdown && playerController.isTopDown) playerCameraModes.NormalMode();
            }
        }
    }

    /// <summary>
    /// Smoothly lerps the player transform from its current rotation to
    /// <paramref name="targetRotation"/> over <paramref name="duration"/> seconds.
    /// After reaching the target, adjusts the CharacterController slope limit
    /// for non-standard gravity angles and self-destructs if onetime is true.
    /// Called by <see cref="OnTriggerEnter"/>.
    /// </summary>
    /// <param name="obj">The player transform to rotate.</param>
    /// <param name="targetRotation">World-space target rotation.</param>
    /// <param name="duration">Duration of the rotation lerp in seconds.</param>
    IEnumerator RotateToTarget(Transform obj, Quaternion targetRotation, float duration)
    {
        playerController.isGrounded = true;
        float timeElapsed = 0f;
        Quaternion startRotation = obj.rotation;

        while (timeElapsed < duration)
        {
            timeElapsed += Time.deltaTime;
            obj.rotation = Quaternion.Lerp(startRotation, targetRotation, timeElapsed / duration);
            yield return null;
        }

        obj.rotation = targetRotation; // Ensure exact final rotation

        // 90 for non-standard gravity angles so CC doesn't fight custom gravity floors; original for clean multiples
        bool isNonStandard = Vector3.Angle(obj.up, Vector3.up) % 90f > 1f;
        playerController.SetSlopeLimitForGravity(isNonStandard);

        if (onetime) { Destroy(gameObject); }
        playerController.isGrounded = false;
    }
}
