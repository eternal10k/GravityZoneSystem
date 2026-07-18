// =============================================================================
// CenterOfAim.cs
// =============================================================================
// Summary:
//   Computes the vertical pitch angle between this transform (the player's
//   aim origin) and the nearest detected mob each frame. The result is fed into
//   the skin Animator's "Verticalposition" float parameter so the upper-body
//   aim-blend animation tracks targets that are above or below the player.
//
//   The calculation is gravity-aware: it derives a local coordinate frame from
//   the player's current "up" direction and character facing, so it works
//   correctly under custom gravity (wall-walking, upside-down, etc.).
//
// Responsibilities:
//   - Poll MobDetector.DetectNearest() each frame to get the nearest target.
//   - Compute the pitch angle in the character's gravity-relative frame.
//   - Smooth the angle over time (lerp) to avoid snapping.
//   - Write the result to the skin Animator's "Verticalposition" parameter.
//
// Called by:
//   - Unity lifecycle (Start, Update) — automatic.
//
// Calls:
//   - MobDetector.DetectNearest()             (every Update)
//   - PlayerAnimManager.skinAnimation.SetFloat() (every Update via VerticalAim)
//
// Component Dependencies (resolved in Initialize via GetComponentInParent):
//   - MobDetector       (sibling or parent component on the player)
//   - PlayerAnimManager (sibling or parent component on the player)
//   - PlayerController  (sibling or parent component on the player)
// =============================================================================

using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Calculates the vertical pitch angle from this transform to the nearest mob and
// feeds it to the skin animator's "Verticalposition" parameter for aim blending.
// Uses MobDetector.DetectNearest() each frame. Gravity-aware (works with custom orientations).
public class CenterOfAim : MonoBehaviour
{
    // -------------------------------------------------------------------------
    // Private State
    // -------------------------------------------------------------------------

    /// <summary>
    /// The vertical angle computed in the previous frame. Used as the starting
    /// point for the per-frame Lerp so the aim blends smoothly rather than
    /// jumping abruptly when target angles change.
    /// </summary>
    private float previousVerticalAngle = 0f;

    /// <summary>
    /// Controls how quickly the smoothed angle tracks the raw angle each frame
    /// (Lerp t = Time.deltaTime * verticalAimLerpSpeed). Higher values mean
    /// tighter, more responsive aim; lower values give a floaty feel.
    /// </summary>
    [SerializeField] private float verticalAimLerpSpeed = 10f;

    // -------------------------------------------------------------------------
    // Public References (populated by Initialize)
    // -------------------------------------------------------------------------

    /// <summary>
    /// The currently targeted mob's transform as reported by MobDetector.
    /// Updated every frame from MobDetector.detectedMob. Used by VerticalAim()
    /// to compute the pitch angle.
    /// </summary>
    public Transform targettedMob;

    /// <summary>
    /// Reference to the PlayerAnimManager, which owns the skin Animator.
    /// Found via GetComponentInParent in Initialize().
    /// </summary>
    public PlayerAnimManager playerAnimManager;

    /// <summary>
    /// Reference to the MobDetector component. Called each Update to refresh
    /// the nearest-mob detection result. Found via GetComponentInParent.
    /// </summary>
    public MobDetector MobDetector;

    /// <summary>
    /// Reference to the PlayerController, used to read the player's current
    /// "up" direction (gravity-relative) and the skinRotator forward vector
    /// for building the local coordinate frame in VerticalAim().
    /// Found via GetComponentInParent in Initialize().
    /// </summary>
    PlayerController playerController;

    // -------------------------------------------------------------------------
    // Unity Lifecycle
    // -------------------------------------------------------------------------

    void Start()
    {
        Initialize();
    }

    void Update()
    {
        // Refresh the nearest-mob result via MobDetector each frame
        MobDetector.DetectNearest(this.transform);
        targettedMob = MobDetector.detectedMob;

        VerticalAim(); // Update the Verticalposition animator parameter
    }

    // -------------------------------------------------------------------------
    // Private Methods
    // -------------------------------------------------------------------------

    /// <summary>
    /// Computes the gravity-relative vertical (pitch) angle to the current
    /// target and writes a smoothed version to the "Verticalposition" animator
    /// float on the skin Animator. Returns early (sets 0) if no target exists
    /// or if the target is at the same position as this transform.
    ///
    /// Algorithm:
    ///   1. Compute the world-space direction vector from this transform to the target.
    ///   2. Determine the character's gravity-aligned coordinate frame using
    ///      PlayerController.transform.up as "up" and the skinRotator's forward
    ///      projected onto the gravity plane as "forward".
    ///   3. Convert the world direction into that local frame.
    ///   4. Derive the pitch angle using Atan2(localDir.y, localDir.z).
    ///   5. Clamp to [-90, 90] and smooth via Lerp against previousVerticalAngle.
    ///
    /// Called by Update() every frame.
    /// </summary>
    private void VerticalAim()
    {
        if (targettedMob == null) return;

        Vector3 toTarget = targettedMob.position - transform.position;

        // Avoid near-zero direction vectors that would produce unstable angles
        if (toTarget.sqrMagnitude < 0.01f)
        {
            playerAnimManager.skinAnimation.SetFloat("Verticalposition", 0);
            return;
        }

        Vector3 worldDirection = toTarget.normalized;

        // Gravity-relative "up" direction from the player's controller transform
        Vector3 characterUp = playerController.transform.up;

        // Project the skin's forward vector onto the gravity plane to get a
        // horizontal forward reference that is stable under custom gravity
        Vector3 flatForward = Vector3.ProjectOnPlane(playerController.skinRotator.forward, characterUp).normalized;

        // Build a rotation frame whose "forward" is the horizontal character facing
        // and whose "up" matches the current gravity direction
        Quaternion gravityRelativeRotation = Quaternion.LookRotation(flatForward, characterUp);

        // Transform the world direction into the gravity-relative local frame
        // so vertical angle math is independent of world orientation
        Vector3 localDir = Quaternion.Inverse(gravityRelativeRotation) * worldDirection;

        // Pitch: signed angle between the local forward axis (z) and the target direction
        // Positive = target is above; negative = target is below
        float verticalAngle = Mathf.Atan2(localDir.y, localDir.z) * Mathf.Rad2Deg;
        float clampedAngle = Mathf.Clamp(verticalAngle, -90f, 90f);

        // Smooth the angle so the upper-body aim transitions without snapping
        float smoothedAngle = Mathf.Lerp(previousVerticalAngle, clampedAngle, Time.deltaTime * verticalAimLerpSpeed);
        previousVerticalAngle = smoothedAngle;

        playerAnimManager.skinAnimation.SetFloat("Verticalposition", smoothedAngle);
    }

    // -------------------------------------------------------------------------
    // Initialisation
    // -------------------------------------------------------------------------

    /// <summary>
    /// Finds all required component references by walking up the parent hierarchy.
    /// Must be called before any Update logic runs. Called by Start().
    /// </summary>
    public void Initialize()
    {
        MobDetector = GetComponentInParent<MobDetector>();
        playerAnimManager = GetComponentInParent<PlayerAnimManager>();
        playerController = GetComponentInParent<PlayerController>();
    }
}
