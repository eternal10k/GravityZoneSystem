// =============================================================================
// PlayerAnimManager.cs
// =============================================================================
// Summary:
//   Central hub for all Animator state changes on the player's equipped objects.
//   It holds references to the skin, backbling, weapon, and familiar animators
//   and exposes named methods that PlayerController and other scripts call
//   instead of touching Animator parameters directly.
//
//   Key behaviours managed here:
//     - Movement speed blend (PlayerSpeed float → walk/run animation).
//     - Grounded/airborne state (IsGrounded bool).
//     - Attack sequence: activating the shooting layer, driving the attack clip,
//       fading out the layer after the attack ends, and a safety timeout if the
//       StopAttacking animation event never fires.
//     - Jump playback.
//     - Hit reaction playback.
//
// Responsibilities:
//   - Find animator and weapon references by tag at runtime via findAnimatableObjects().
//   - Expose clean methods (Grounded, NotGrounded, Attacking, StopAttacking,
//     Jumping, movementSpeedChange, Hit) that callers use to drive animations.
//   - Manage the isAttacking gate so rapid attack inputs do not overlap.
//   - Run WaitThenFade to smoothly zero the shooting layer after attacking stops.
//   - Run AttackTimeout as a fallback in case the animation event never fires.
//
// Called by:
//   - PlayerController.Initialize()        → findAnimatableObjects()
//   - PlayerController.CheckGroundStatus() → Grounded() / NotGrounded()
//   - PlayerController.OnAttack()          → Attacking()
//   - PlayerController.Jump()              → Jumping()
//   - PlayerController.Slowdown()          → Hit()
//   - PlayerController.MovePlayer()        → movementSpeedChange() every frame
//   - AnimationEventsCaller (Animator event) → StopAttacking()
//
// Calls:
//   - Animator.SetBool / SetFloat / SetLayerWeight / CrossFade / Play
//   - PlayerController.currentSpeed  (read in movementSpeedChange)
//   - RangedWeapon.attackSpeed       (read in Attacking for animation speed)
// =============================================================================

using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Manages all animator state changes for the player's skin, weapon, backbling, and familiar.
// findAnimatableObjects() is called by PlayerController.Initialize().
// Grounded/NotGrounded are called by PlayerController.CheckGroundStatus().
// Attacking() is called by PlayerController.OnAttack().
// movementSpeedChange() is called by PlayerController.MovePlayer() every frame.
// Jumping() is called by PlayerController.Jump().
// Hit() is called by PlayerController.Slowdown().
public class PlayerAnimManager : MonoBehaviour
{
    // -------------------------------------------------------------------------
    // Animator References (populated at runtime by findAnimatableObjects)
    // -------------------------------------------------------------------------

    private float idletimer;
    private int danceHash;
    [SerializeField] private float timetoDance = 60f;




    /// <summary>
    /// Animator on the player's visual skin mesh. Drives movement, grounded,
    /// dashing, and upper-body shooting layers. Found by the "Skin" tag.
    /// </summary>
    public Animator skinAnimation;

    /// <summary>
    /// Animator on the backbling GameObject. Mirrors IsGrounded so wings/
    /// arm-shields animate correctly when airborne. Found by the "BackBling" tag.
    /// </summary>
    public Animator backBlingAnimator;

    /// <summary>
    /// Animator on the weapon GameObject. Currently found by tag but not driven
    /// directly by this class; kept as a reference for future extension.
    /// Found by the "Weapon" tag.
    /// </summary>
    public Animator weaponAnimator;

    /// <summary>
    /// Animator on the familiar/pet GameObject. Found by the "Familiar" tag.
    /// Currently available for future use; not driven by any method in this class.
    /// </summary>
    public Animator familiarAnimator;

    // -------------------------------------------------------------------------
    // Combat / Animation Speed
    // -------------------------------------------------------------------------

    /// <summary>
    /// Reference to the RangedWeapon component on the current weapon. Read in
    /// Attacking() to set the "AttackSpeed" animator float so the attack clip
    /// plays at the correct rate for the equipped weapon. Found by the "Weapon" tag.
    /// </summary>
    public RangedWeapon ranged;

    /// <summary>
    /// Cached value of ranged.attackSpeed used as the "AttackSpeed" float
    /// parameter. Default 1.0 (normal speed). Updated each time Attacking() runs.
    /// </summary>
    public float weaponAniSpeed = 1f;

    /// <summary>
    /// Tracks the current vertical aim angle (set externally by CenterOfAim
    /// via skinAnimation.SetFloat). Stored here for inspection in the editor.
    /// </summary>
    public float Verticalposition;

    /// <summary>
    /// Cached movement speed read from PlayerController.currentSpeed each frame
    /// by movementSpeedChange(). Rounded to an integer before being set on the
    /// animator to avoid unnecessary float parameter updates.
    /// </summary>
    float currentSpeed;

    // -------------------------------------------------------------------------
    // Shooting Layer Fade Settings
    // -------------------------------------------------------------------------

    /// <summary>
    /// How long (seconds) to wait after StopAttacking() is called before
    /// beginning to fade the shooting layer weight down. Gives the end-of-attack
    /// animation a chance to finish before disappearing.
    /// </summary>
    [SerializeField] private float stopShootingDelay = 0.3f;

    /// <summary>
    /// Duration in seconds of the smooth fade-out of the shooting layer weight
    /// from its current value to 0. Shorter values give a snappier transition.
    /// </summary>
    [SerializeField] private float fadeDuration = 0.1f;

    // -------------------------------------------------------------------------
    // Coroutine Handles
    // -------------------------------------------------------------------------

    /// <summary>
    /// Reference to the currently running WaitThenFade coroutine, or null.
    /// Stored so it can be cancelled if the player starts attacking again
    /// before the fade completes, preventing the layer weight from being
    /// zeroed mid-attack.
    /// </summary>
    private Coroutine fadeRoutine;

    /// <summary>
    /// Reference to the currently running AttackTimeout coroutine, or null.
    /// Stored so it can be cancelled by StopAttacking() when the animation
    /// event fires normally, avoiding a double-clear of isAttacking.
    /// </summary>
    private Coroutine attackTimeoutRoutine;

    // -------------------------------------------------------------------------
    // State Flags
    // -------------------------------------------------------------------------

    /// <summary>
    /// True while the shooting layer is active (weight > 0 or transitioning up).
    /// Used by WaitThenFade to abort the fade if the player resumes shooting
    /// before the delay expires.
    /// </summary>
    private bool isShooting;

    /// <summary>
    /// True from the moment Attacking() is entered until StopAttacking() (or
    /// the AttackTimeout fallback) clears it. Acts as a re-entry gate: Attacking()
    /// returns immediately if this is already true, preventing overlapping attacks.
    /// </summary>
    public bool isAttacking;

    // -------------------------------------------------------------------------
    // Reference Acquisition
    // -------------------------------------------------------------------------

    /// <summary>
    /// Locates all animated GameObjects by their tags and caches their Animator
    /// components. Also caches the RangedWeapon component from the weapon.
    /// Must be called after the loadout has been spawned so the tagged objects
    /// exist in the scene.
    ///
    /// Called by PlayerController.Initialize() immediately after SpawnLoadout().
    /// May also be called again by Relook() after a hot-swap with a brief delay.
    /// </summary>
    /// 
    public void findAnimatableObjects()
    {
        skinAnimation = GameObject.FindGameObjectWithTag("Skin").GetComponent<Animator>();
        backBlingAnimator = GameObject.FindGameObjectWithTag("BackBling").GetComponent<Animator>();
        weaponAnimator = GameObject.FindGameObjectWithTag("Weapon").GetComponent<Animator>();
        familiarAnimator = GameObject.FindGameObjectWithTag("Familiar").GetComponent<Animator>();
        ranged = GameObject.FindGameObjectWithTag("Weapon").GetComponent<RangedWeapon>();
        
        danceHash = Animator.StringToHash("Bored");
    }

    // -------------------------------------------------------------------------
    // Grounded State
    // -------------------------------------------------------------------------

    /// <summary>
    /// Sets the "IsGrounded" bool to true on both the skin and backbling
    /// animators. Guarded by a current-value check to avoid redundant Animator
    /// calls every frame while already grounded.
    ///
    /// Called by PlayerController.CheckGroundStatus() when grounded is detected.
    /// </summary>
    public void Grounded()
    {
        if (skinAnimation != null && !skinAnimation.GetBool("IsGrounded"))
        {
            skinAnimation.SetBool("IsGrounded", true);
            backBlingAnimator.SetBool("IsGrounded", true);
        }
    }

    /// <summary>
    /// Sets the "IsGrounded" bool to false on both the skin and backbling
    /// animators, triggering airborne animations.
    ///
    /// Called by PlayerController.CheckGroundStatus() when the player is in the air.
    /// </summary>
    public void NotGrounded()
    {
        skinAnimation.SetBool("IsGrounded", false);
        backBlingAnimator.SetBool("IsGrounded", false);
    }

    // -------------------------------------------------------------------------
    // Attack Sequence
    // -------------------------------------------------------------------------

    /// <summary>
    /// Begins the attack animation sequence on the skin animator:
    ///   1. Returns immediately (re-entry guard) if isAttacking is already true.
    ///   2. Sets isAttacking and isShooting, cancels any in-progress fade.
    ///   3. For ranged weapons: brings the shooting layer (layer 1) to full weight,
    ///      sets the "AttackSpeed" float from the weapon's attackSpeed, enables the
    ///      "Shooting" bool, and CrossFades into the "Attack" clip.
    ///   4. Starts AttackTimeout as a safety net in case StopAttacking never fires.
    ///
    /// Called by PlayerController.OnAttack() on each attack input event.
    /// </summary>
    public void Attacking()
    {
        // Re-entry guard: one attack at a time
        if (isAttacking) return;
        isAttacking = true;
        isShooting = true;

        // Cancel any fade-out that might still be in progress from the last attack
        if (fadeRoutine != null)
        {
            StopCoroutine(fadeRoutine);
            fadeRoutine = null;
        }

        // Only run ranged attack logic if this weapon is a ranged weapon
        if (weaponAnimator.gameObject.GetComponent<RangedWeapon>() != null)
        {
            // Fully enable the shooting layer so it blends over the base movement
            skinAnimation.SetLayerWeight(1, 1);

            if (ranged != null)
            {
                weaponAniSpeed = ranged.attackSpeed; // Use weapon-specific animation speed
            }

            skinAnimation.SetBool("Shooting", true);
            skinAnimation.SetFloat("AttackSpeed", weaponAniSpeed);

            // CrossFade with 0 transition time so the clip starts immediately on layer 1
            skinAnimation.CrossFade("Attack", 0f, 1, 0f);

            if (fadeRoutine != null)
            {
                StopCoroutine(fadeRoutine);
                fadeRoutine = null;
            }

            // Start (or restart) the fallback timeout coroutine
            if (attackTimeoutRoutine != null)
            {
                StopCoroutine(attackTimeoutRoutine);
                attackTimeoutRoutine = null;
            }
            attackTimeoutRoutine = StartCoroutine(AttackTimeout());
        }
    }

    /// <summary>
    /// Clears the attack gate, cancels the timeout fallback, and starts the
    /// WaitThenFade coroutine to smoothly remove the shooting layer.
    ///
    /// Called by AnimationEventsCaller.StopAttacking() via an Animator animation
    /// event placed at the end of the Attack clip. If this event never fires (e.g.
    /// the animation is interrupted), AttackTimeout() clears isAttacking instead.
    /// </summary>
    public void StopAttacking()
    {
        isAttacking = false;

        // The normal path fired, so the safety timeout is no longer needed
        if (attackTimeoutRoutine != null)
        {
            StopCoroutine(attackTimeoutRoutine);
            attackTimeoutRoutine = null;
        }

        // Reset vertical aim so the upper body relaxes after the attack
        skinAnimation.SetFloat("Verticalposition", 0);
        isShooting = false;
        fadeRoutine = StartCoroutine(WaitThenFade());
    }

    // -------------------------------------------------------------------------
    // Jump
    // -------------------------------------------------------------------------

    /// <summary>
    /// Plays the "Jump" animation state immediately from the beginning (0f
    /// normalised time) on any layer. No blend is used so the jump snaps
    /// instantly to the start of the clip.
    ///
    /// Called by PlayerController.Jump() when the player presses jump while grounded.
    /// </summary>
    public void Jumping()
    {
        skinAnimation.Play("Jump", -1, 0f);
    }

    // -------------------------------------------------------------------------
    // Movement Speed
    // -------------------------------------------------------------------------

    /// <summary>
    /// Reads PlayerController.currentSpeed, rounds it, and sets the "PlayerSpeed"
    /// float on the skin animator so the movement blend tree transitions between
    /// idle, walk, and run animations correctly.
    ///
    /// Called by PlayerController.MovePlayer() every frame.
    /// </summary>
    public void movementSpeedChange()
    {
        currentSpeed = Mathf.Round(GetComponent<PlayerController>().currentSpeed);

        if (skinAnimation)
        {
            skinAnimation.SetFloat("PlayerSpeed", currentSpeed);
        }
    }

    // -------------------------------------------------------------------------
    // Loadout Hot-Swap Helper
    // -------------------------------------------------------------------------

    /// <summary>
    /// Clears the isAttacking gate (to prevent a permanent lock after a weapon
    /// swap mid-animation) and re-runs findAnimatableObjects() with a small delay
    /// to allow newly instantiated tagged objects to appear in the scene.
    ///
    /// Useful after LoadoutManager.RespawnWeapon() or similar mid-game reloads.
    /// </summary>
    public void Relook()
    {
        isAttacking = false; // Prevent the gate from locking after a weapon swap
        Invoke("findAnimatableObjects", 0.01f);
    }

    // -------------------------------------------------------------------------
    // Hit Reaction
    // -------------------------------------------------------------------------

    /// <summary>
    /// Plays the "Hit" animation state on the skin animator to give visual
    /// feedback when the player takes damage.
    ///
    /// Called by PlayerController.Slowdown() (triggered from PlayerHealth.TakeDamage).
    /// </summary>
    public void Hit()
    {
        skinAnimation.Play("Hit");
    }

    // -------------------------------------------------------------------------
    // Private Coroutines
    // -------------------------------------------------------------------------

    /// <summary>
    /// Fallback safety coroutine started by Attacking(). Waits one frame for
    /// the animator to transition to the new clip, reads the clip length, then
    /// waits for the expected clip duration (scaled by attackSpeed) plus a small
    /// buffer. If isAttacking is still true when the wait expires, it force-clears
    /// it and logs a warning, recovering from the case where the StopAttacking
    /// animation event never fired.
    ///
    /// Cancelled immediately by StopAttacking() on the normal code path.
    /// </summary>
    private IEnumerator AttackTimeout()
    {
        yield return null; // Wait one frame so the animator transitions to the new clip

        float clipLength = 1f;
        AnimatorClipInfo[] clipInfo = skinAnimation.GetCurrentAnimatorClipInfo(1);
        if (clipInfo.Length > 0)
            clipLength = clipInfo[0].clip.length;

        // Expected duration = clip length / attack speed, plus a safety margin
        float timeout = (clipLength / Mathf.Max(weaponAniSpeed, 0.1f)) + 0.2f;
        yield return new WaitForSeconds(timeout);

        if (isAttacking)
        {
            isAttacking = false;
            Debug.LogWarning("[PlayerAnimManager] Attack timeout — isAttacking force-cleared (StopAttacking event did not fire).");
        }
        attackTimeoutRoutine = null;
    }

    /// <summary>
    /// Waits stopShootingDelay seconds after StopAttacking() is called, then
    /// linearly fades the shooting layer weight from its current value to 0 over
    /// fadeDuration seconds. The fade is aborted at any point if isShooting
    /// becomes true (meaning the player started another attack), preventing the
    /// layer from being zeroed while an attack is in progress.
    ///
    /// Started by StopAttacking().
    /// </summary>
    private IEnumerator WaitThenFade()
    {
        yield return new WaitForSeconds(stopShootingDelay);

        // Abort if the player started shooting again during the delay
        if (isShooting) yield break;

        float start = skinAnimation.GetLayerWeight(1);
        float t = 0f;

        while (t < fadeDuration)
        {
            // Abort mid-fade if shooting resumes
            if (isShooting) break;

            t += Time.deltaTime;

            float w = Mathf.Lerp(start, 0f, t / fadeDuration);
            skinAnimation.SetLayerWeight(1, w);

            yield return null;
        }

        // Guarantee the layer is fully off after the fade completes
        skinAnimation.SetLayerWeight(1, 0f);
        skinAnimation.SetBool("Shooting", false);
    }

    void Update()
    {
        // Increment idle timer and trigger bored animation if idle for too long
        if (currentSpeed == 0 && !isAttacking)
        {
            idletimer += Time.deltaTime;
            if (idletimer >= timetoDance)
            {
                skinAnimation.SetTrigger(danceHash);
                idletimer = 0f; // Reset timer after triggering bored animation

            }
        }
        else
        {
            idletimer = 0f; // Reset timer if moving or attacking
            skinAnimation.ResetTrigger(danceHash);
        }
    }
}
