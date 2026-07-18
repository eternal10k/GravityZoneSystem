// =============================================================================
// PlayerController.cs
// =============================================================================
// Summary:
//   The central player script. Owns movement, gravity simulation, camera
//   rotation, jump/double-jump, enemy targeting, and all Input System event
//   handlers. It coordinates every other major player system:
//     - LoadoutManager  — spawned on Awake via Initialize().
//     - PlayerAnimManager — notified of speed, grounded, jump, attack, and hit events.
//     - MobDetector       — queried on attacks and for targeting.
//     - PlayerCameraModes — switched by orientation and input events.
//     - Backbling (IActionable) — invoked via currentBackbling on action input.
//     - PlayerHealth      — drives TakeDamage and slow effects.
//
// Responsibilities:
//   - Process WASD/stick movement and translate it into CharacterController moves,
//     respecting all gravity orientations (normal, upside-down, sideways, top-down).
//   - Simulate gravity and clamped fall speed each frame in MovePlayer().
//   - Handle grounded detection with coyote time in CheckGroundStatus().
//   - Drive camera rotation in ViewControls() across all orientation modes.
//   - Support standard jump, double jump (with FX), and gravity freeze.
//   - Auto-rotate the skin toward targeted enemies on attack.
//   - Apply and recover from a speed-slow effect (ApplySlow / Slowdown).
//   - Set slope limit for non-standard gravity angles (SetSlopeLimitForGravity).
//
// Called by:
//   - Unity Input System → OnMove, OnLook, OnJump, OnAttack, OnAction, PauseGame
//   - NorthInfo.cs       → GravityFreeze(), SetSlopeLimitForGravity()
//   - PlayerHealth.cs    → ApplySlow()
//   - PlayerCameraModes  → reads/writes isTopDown, isSideways, isUpsideDown
//   - Backbling.Initialize() → writes currentBackbling
//
// Calls:
//   - LoadoutManager.SpawnLoadout()
//   - PlayerAnimManager.findAnimatableObjects / Grounded / NotGrounded / Attacking
//     / Jumping / movementSpeedChange / Hit
//   - MobDetector.DetectClosestMob()
//   - SensitivityManager.ScaleLook()
//   - PauseMenu.PauseGame()
//   - IActionable.Action() on the currentBackbling
// =============================================================================

using System.Collections;
using System.Collections.Generic;
using UnityEngine.InputSystem;
using UnityEngine;
using Unity.VisualScripting;

// Core player movement, gravity, camera rotation, and input handler.
// Coordinates with PlayerAnimManager, LoadoutManager, MobDetector, and PlayerCameraModes.
// GravityFreeze() is called by NorthInfo.cs; ApplySlow() is called by PlayerHealth.cs.
public class PlayerController : MonoBehaviour
{
    #region Player Movement Stats
    [Header("Player Movement Stats")]

    /// <summary>Base movement speed applied to all horizontal movement each frame.</summary>
    public float playerSpeed = 6f;

    /// <summary>How quickly the character and camera rotate, used as a Slerp/lerp t multiplier.</summary>
    public float rotationSpeed = 1.0f;

    /// <summary>Gravity acceleration magnitude in units per second squared.</summary>
    public float gravity = 9.81f;

    /// <summary>
    /// Multiplier applied to the gravity each frame while airborne. Values above
    /// 1 produce heavier, faster-falling movement.
    /// </summary>
    public float fallMultiplier = 1.0f;

    /// <summary>
    /// Radius for the ground-check sphere and supplementary raycast. Tune to
    /// match the CharacterController's step offset and capsule size.
    /// </summary>
    public float groundDistance = 0.5f;

    /// <summary>Vertical impulse applied by Jump() as the starting velocity.</summary>
    public float jumpHeight = 3.0f;

    /// <summary>
    /// Multiplier on jumpHeight used for the double-jump impulse. Values above
    /// 1 make the second jump higher than the first.
    /// </summary>
    public float doublejumpMult = 1.5f;

    /// <summary>
    /// Maximum speed in the downward direction. Prevents the velocity accumulating
    /// indefinitely during long falls.
    /// </summary>
    public float terminalVelocity = 15f;

    /// <summary>Dash speed (reserved for future use; current dash is handled by Wings).</summary>
    public float dashSpeed;

    /// <summary>Dash duration (reserved for future use).</summary>
    public float dashTime;

    /// <summary>Multiplier applied to playerSpeed when sprinting (reserved).</summary>
    public float sprintMultiplier;

    /// <summary>Stamina consumed per second while sprinting (reserved).</summary>
    public float usedStaminaSprint;

    /// <summary>Stamina consumed per dash (reserved).</summary>
    public float usedStaminaDash;

    /// <summary>Generic time divider shared by multiple time-based calculations.</summary>
    public float timeDivider;
    #endregion

    #region Player Movement Variables
    [Header("Player Movement Variables")]

    /// <summary>
    /// Raw WASD / left-stick input read each frame by OnMove(). X = strafe,
    /// Y = forward/back. The X component is negated when isUpsideDown is true.
    /// </summary>
    [SerializeField] public Vector2 moveInput;

    /// <summary>
    /// Accumulated gravity and jump velocity. Modified every frame in MovePlayer()
    /// and passed to CharacterController.Move().
    /// </summary>
    [SerializeField] public Vector3 velocity;

    /// <summary>Used by CalculateSpeed() to measure travel distance each FixedUpdate.</summary>
    [SerializeField] private Vector3 previousPosition;

    /// <summary>
    /// Smoothed movement speed (average of the last speedSampleCount samples).
    /// Read by PlayerAnimManager.movementSpeedChange() to drive animation blending.
    /// </summary>
    [SerializeField] public float currentSpeed;

    /// <summary>Mouse delta or right-stick input from OnLook(), scaled by SensitivityManager.</summary>
    [SerializeField] private Vector2 lookInput;

    /// <summary>Accumulated vertical camera rotation (pitch), clamped per orientation mode.</summary>
    [SerializeField] private float camUpDown;

    /// <summary>The pause menu Canvas; found lazily in PauseGame().</summary>
    [SerializeField] private GameObject canvas;

    /// <summary>
    /// True while a RotateTowardsTarget/RotateTowardsTopDown coroutine is running.
    /// Prevents manual rotation overriding the auto-aim during the snap frames.
    /// </summary>
    [SerializeField] private bool isAutorotating = false;

    /// <summary>True when the player is standing on ground (with coyote-time tolerance).</summary>
    public bool isGrounded;

    /// <summary>Becomes true on landing and false after the second jump is consumed.</summary>
    [SerializeField] private bool canDoubleJump;

    /// <summary>
    /// Time (seconds) since the player last left the ground. Used to implement
    /// coyote time: isGrounded is not cleared until this exceeds groundedDelay.
    /// </summary>
    [SerializeField] private float elapseSinceGroundLost = 0f;

    /// <summary>
    /// How many seconds of coyote time to allow. The player can jump for up to
    /// this many seconds after walking off a ledge.
    /// </summary>
    [SerializeField] private float groundedDelay = 0.2f;

    /// <summary>Auto-rotation speed used by RotateTowardsTarget (not currently exposed).</summary>
    public float playerAutoRotation = 2f;

    /// <summary>Horizontal camera rotation accumulated each frame in ViewControls().</summary>
    float rotationAmount;

    /// <summary>Vertical camera delta computed each frame in ViewControls().</summary>
    float camUp;

    /// <summary>Accumulated horizontal camera/body rotation for sideways and upside-down modes.</summary>
    float camsides;

    /// <summary>
    /// Horizontal movement modifier. Set to -1 in upside-down sideways combos
    /// to correct directional inversion. Default 1.
    /// </summary>
    public float modifierX = 1f;

    /// <summary>Vertical movement modifier (reserved for future gravity orientation use).</summary>
    public float modifierY = 1f;

    /// <summary>
    /// Global movement lock. Set to false by GravityFreeze() during a gravity
    /// transition; MovePlayer() zeroes all inputs while false.
    /// </summary>
    public bool canMove = true;

    /// <summary>
    /// Gravity toggle. Set to false by GravityFreeze() and by backbling abilities
    /// (Wings.Dash, Arms.ShieldRam) to suspend downward acceleration mid-ability.
    /// </summary>
    public bool canFall = true;

    /// <summary>
    /// True while the player is in an upside-down gravity zone. Set by NorthInfo.
    /// Affects look-input sign and movement axis X inversion.
    /// </summary>
    public bool isUpsideDown = false;

    /// <summary>
    /// True while the player is wall-running (sideways gravity). Set by NorthInfo.
    /// Affects ViewControls() axis mapping and triggers SpiderMode camera.
    /// </summary>
    public bool isSideways = false;

    /// <summary>
    /// True while the top-down camera is active. Set by PlayerCameraModes and
    /// NorthInfo. Locks rotation to tempNorth in ViewControls().
    /// </summary>
    public bool isTopDown = false;

    /// <summary>
    /// Prevents multiple concurrent auto-aim rotations. Set to false after the
    /// rotation coroutine cooldown expires.
    /// </summary>
    public bool canRotateToAim = true;

    /// <summary>
    /// Euler angle that replaces the player's rotation each frame in top-down mode.
    /// Set by NorthInfo to align the player to the zone's "north" direction.
    /// </summary>
    public Vector3 tempNorth = Vector3.zero;

    /// <summary>Handle for the current rotation auto-aim coroutine (unused externally).</summary>
    private Coroutine rotateCoroutine;

    /// <summary>
    /// Handle for the current slow coroutine. Non-null while a slow is active;
    /// ApplySlow() blocks new slows while this is non-null to prevent stacking.
    /// </summary>
    private Coroutine slowroutine;

    /// <summary>
    /// Stores playerSpeed before it is modified by slow effects or backbling
    /// abilities. Restored in Slowdown() cleanup. Also adjusted by Backbling.Initialize().
    /// </summary>
    public float tempPlayerSpeed;

    /// <summary>Particle effect prefab instantiated at the player's position on double-jump.</summary>
    public GameObject doubleJumpFx;

    /// <summary>Circular buffer of recent per-frame speed samples for smoothing.</summary>
    private Queue<float> speedSamples = new Queue<float>();

    /// <summary>Number of frames to average in the speed smoothing window.</summary>
    private const int speedSampleCount = 10;

    /// <summary>CharacterController.slopeLimit at startup; restored by SetSlopeLimitForGravity.</summary>
    private float originalSlopeLimit;
    #endregion

    #region Player Related Components
    [Header("Player Related Components")]

    /// <summary>Unity's CharacterController component; drives all capsule movement and collision.</summary>
    CharacterController playerController;

    /// <summary>Handles all animator state changes. Resolved in Initialize().</summary>
    PlayerAnimManager playerAnimManager;

    /// <summary>Manages spawning and swapping the player's loadout. Resolved in Initialize().</summary>
    LoadoutManager playerLoadout;

    /// <summary>
    /// World-space transform used as the origin for the ground-check sphere and
    /// downward raycast. Should be placed at the bottom of the capsule.
    /// </summary>
    public Transform groundCheck;

    /// <summary>
    /// Drives the camera's pitch (up/down tilt). Rotated in ViewControls() by
    /// camUpDown each frame.
    /// </summary>
    public Transform cameraRotator;

    /// <summary>
    /// The visual skin mesh root transform. Rotated to face movement direction
    /// in MovePlayer() and snapped toward enemies in the auto-aim coroutines.
    /// </summary>
    public Transform skinRotator;

    /// <summary>Optional Cinemachine look target; not driven directly by this script.</summary>
    public Transform camTarget;

    /// <summary>Layer mask used by the ground-check sphere and raycast.</summary>
    public LayerMask groundMask;

    /// <summary>Finds nearby enemies for targeting. Called via DetectnAttack().</summary>
    public MobDetector mobDetector;

    /// <summary>
    /// The currently locked enemy transform. Written by MobDetector.DetectClosestMob()
    /// and cleared after the auto-aim cooldown expires. Read by the aim coroutines.
    /// </summary>
    public Transform targettedMob = null;

    /// <summary>Manages which Cinemachine camera is active. Resolved in Initialize().</summary>
    public PlayerCameraModes cameraMode;

    [Header("Attached Gear")]

    /// <summary>
    /// The currently equipped backbling GameObject. Written by Backbling.Initialize()
    /// and cleared by Backbling.OnDestroy(). Used by OnAction() to find IActionable.
    /// </summary>
    public GameObject currentBackbling;
    #endregion

    #region Automated Calls

    /// <summary>
    /// Unity Awake: runs before Start on all objects. Calls Initialize() to wire
    /// up all component references and trigger the loadout spawn.
    /// </summary>
    private void Awake()
    {
        Initialize(); // Set up all components and loadouts
    }

    /// <summary>Caches the baseline playerSpeed into tempPlayerSpeed for Slowdown recovery.</summary>
    private void Start()
    {
        tempPlayerSpeed = playerSpeed; // Store original speed for modifications
    }

    /// <summary>Per-frame update: ground check, camera, and movement in that order.</summary>
    private void Update()
    {
        CheckGroundStatus();    // Evaluate if grounded / apply grounded logic
        ViewControls();         // Process look input / camera rotation
        MovePlayer();           // Handle walking, gravity, rotation
    }

    /// <summary>
    /// Fixed-timestep update for stable speed calculation. FixedUpdate runs at
    /// a constant rate independent of frame rate so distance-per-tick is reliable.
    /// </summary>
    private void FixedUpdate()
    {
        CalculateSpeed(); // Runs in fixed timestep for stable speed values
    }

    /// <summary>
    /// Resolves all required component references and kicks off the loadout spawn.
    /// Called on Awake. Safe to call again (e.g. after a respawn) as all calls
    /// are idempotent Get* lookups.
    /// </summary>
    public void Initialize()
    {
        // Grab required components
        playerController = this.GetComponent<CharacterController>();
        originalSlopeLimit = playerController.slopeLimit;
        playerLoadout = this.GetComponent<LoadoutManager>();
        playerAnimManager = this.GetComponent<PlayerAnimManager>();
        cameraMode = GetComponent<PlayerCameraModes>();
        mobDetector = GetComponent<MobDetector>();

        // Calls LoadoutManager.SpawnLoadout() and PlayerAnimManager.findAnimatableObjects()
        playerLoadout.SpawnLoadout();
        playerAnimManager.findAnimatableObjects();
    }
    #endregion

    #region Input Processors

    /// <summary>
    /// Unity Input System callback for the Move action.
    /// Reads the 2D axis value and stores it in moveInput. When the player is
    /// upside-down (but not top-down), the X axis is negated so left/right
    /// remain intuitive despite the inverted orientation.
    /// </summary>
    public void OnMove(InputAction.CallbackContext value)
    {
        // Invert X-axis when upside-down (unless top-down)
        if (isUpsideDown && !isTopDown)
        {
            moveInput = value.ReadValue<Vector2>();
            moveInput.x = -moveInput.x;
        }
        else moveInput = value.ReadValue<Vector2>();
    }

    /// <summary>
    /// Unity Input System callback for the Look action.
    /// Scales the raw mouse/stick delta via SensitivityManager (if present) and
    /// stores the result in lookInput for use by ViewControls() each frame.
    /// Falls back to unscaled raw input if SensitivityManager is absent.
    /// </summary>
    public void OnLook(InputAction.CallbackContext value)
    {
        Vector2 raw = value.ReadValue<Vector2>();
        var dev = value.control?.device;

        // Calls SensitivityManager.ScaleLook() if manager exists
        if (SensitivityManager.Instance != null)
            lookInput = SensitivityManager.Instance.ScaleLook(raw, dev);
        else
        {
            lookInput = raw; // Fallback: use raw delta without scaling
            Debug.Log("ya jodimos");
        }
    }

    /// <summary>
    /// Unity Input System callback for the Jump action.
    /// On the "performed" phase: jumps if grounded, or double-jumps if airborne
    /// and canDoubleJump is still available.
    /// </summary>
    public void OnJump(InputAction.CallbackContext value)
    {
        if (value.performed)
        {
            if (isGrounded) Jump();
            else if (canDoubleJump) DoubleJump();
        }
    }

    /// <summary>
    /// Unity Input System callback for the Attack action.
    /// On the "started" phase: detects the closest mob, starts an auto-aim
    /// coroutine appropriate for the current camera mode, and triggers the attack
    /// animation via PlayerAnimManager.Attacking().
    /// </summary>
    public void OnAttack(InputAction.CallbackContext context)
    {
        if (context.started)
        {
            DetectnAttack(); // Find closest mob and write to targettedMob

            // Choose rotation coroutine based on camera mode
            if (isTopDown)
                StartCoroutine(RotateTowardsTopDown(targettedMob, 0.2f));
            else
                StartCoroutine(RotateTowardsTarget(targettedMob, 0.5f));

            playerAnimManager.Attacking();
        }
    }

    /// <summary>
    /// Unity Input System callback for the Action button.
    /// Retrieves the IActionable interface from the current backbling and calls
    /// Action() on it, which triggers the equipped ability (e.g. Wings.Dash,
    /// Arms.ShieldRam). Does nothing if no backbling is equipped.
    /// </summary>
    public void OnAction(InputAction.CallbackContext context)
    {
        if (context.started)
        {
            if (currentBackbling == null) return;

            IActionable actionScript = currentBackbling.GetComponent<IActionable>();
            if (actionScript != null) actionScript.Action();
        }
    }
    #endregion

    #region Player Behaviors

    /// <summary>
    /// Core movement method called every Update:
    ///   1. Returns early (zeroes input and velocity) if canMove is false.
    ///   2. Builds a horizontal movement vector from moveInput relative to the
    ///      player's orientation (factoring in modifierX/Y for gravity modes).
    ///   3. Applies gravity to the velocity accumulator based on grounded/canFall state:
    ///        - Airborne + canFall: accumulates gravity, clamps at terminalVelocity.
    ///        - !canFall: zeroes velocity (used by gravity-freeze and backbling abilities).
    ///        - Grounded: applies light gravity to keep the capsule pressed to the ground.
    ///   4. Adds the velocity to movement and calls CharacterController.Move().
    ///   5. Rotates skinRotator to face the movement direction (skipped during auto-aim).
    ///   6. Calls PlayerAnimManager.movementSpeedChange() for animation updates.
    /// </summary>
    private void MovePlayer()
    {
        // Prevent movement entirely while canMove is false (e.g. gravity transition)
        if (!canMove)
        {
            moveInput = Vector2.zero;
            velocity = Vector3.zero;
            return;
        }

        // Build movement vector relative to player orientation
        // modifierX/Y allow axis inversion for special gravity states
        Vector3 move = (transform.right * moveInput.x * modifierX +
                        transform.forward * moveInput.y * modifierY);

        Vector3 totalMove = move * playerSpeed;

        // Gravity logic — all directions relative to local "up" for custom gravity
        if (!isGrounded && canFall)
        {
            // Accumulate gravity downward relative to local up
            velocity += -transform.up * gravity * fallMultiplier * Time.deltaTime;

            // Clamp: if the component of velocity along -up exceeds terminal, project and cap
            if (Vector3.Dot(velocity, -transform.up) > terminalVelocity)
            {
                velocity = Vector3.ProjectOnPlane(velocity, transform.up)
                        - transform.up * terminalVelocity;
            }
        }
        else if (!canFall)
        {
            // Freeze gravity (used during gravity manipulation, e.g. GravityFreeze, Wings.Dash)
            velocity = Vector3.zero;
        }
        else if (isGrounded)
        {
            // Small downward push each frame to keep the capsule stuck to the ground surface
            velocity += -transform.up * gravity * Time.deltaTime;
        }

        // Combine lateral movement and gravity/jump velocity
        totalMove += velocity;

        // Apply final movement through the CharacterController
        playerController.Move(totalMove * Time.deltaTime);

        // Rotate the visual model to face movement; skipped while auto-aiming at an enemy
        if (move != Vector3.zero && skinRotator != null)
        {
            Vector3 targetDirection = move.normalized;
            Quaternion targetRotation = Quaternion.LookRotation(targetDirection, transform.up);

            if (!isAutorotating)
            {
                skinRotator.rotation = Quaternion.Slerp(
                    skinRotator.rotation,
                    targetRotation,
                    rotationSpeed * Time.deltaTime
                );
            }
        }

        playerAnimManager.movementSpeedChange(); // Notify animator of speed change
    }

    /// <summary>
    /// Processes look input and rotates the camera and player body.
    /// Handles three orientation modes:
    ///   - Sideways: axes are swapped and pitch/yaw limits are tightened for wall-running.
    ///   - Upside-down (not sideways): X and Y axes are negated to keep controls intuitive.
    ///   - Normal: standard FPS — Y rotates the cameraRotator pitch, X rotates the body yaw.
    ///   - Top-down (any orientation): overrides body rotation to tempNorth each frame,
    ///     locking direction for isometric play.
    /// </summary>
    private void ViewControls()
    {
        // Sideways / wall-running mode: swap which axis controls yaw vs pitch
        if (isSideways)
        {
            rotationAmount = lookInput.y * rotationSpeed * Time.deltaTime;
            camUp = lookInput.x * rotationSpeed * Time.deltaTime;

            camsides += rotationAmount;
            camsides = Mathf.Clamp(camsides, -45f, 45f); // Tighter yaw limit for wall-running

            camUpDown -= camUp;
            camUpDown = Mathf.Clamp(camUpDown, -10f, 20f); // Constrained pitch for sideways

            cameraRotator.transform.localRotation =
                Quaternion.Euler(camUpDown, camsides, 0f);
        }

        // Normal and upside-down rotation (both use cameraRotator + body yaw)
        if (!isSideways)
        {
            if (isUpsideDown)
            {
                // Negate both axes to compensate for the inverted orientation
                rotationAmount = -lookInput.x * rotationSpeed * Time.deltaTime;
                camUp = -lookInput.y * rotationSpeed * Time.deltaTime;

                camUpDown -= camUp;
                camUpDown = Mathf.Clamp(camUpDown, -35f, 70f);

                camsides += rotationAmount;
                camsides = Mathf.Clamp(camsides, -70f, 70f);

                cameraRotator.transform.localRotation =
                    Quaternion.Euler(camUpDown, camsides, 0f);
            }
            else
            {
                // Standard first/third-person look: body rotates on Y, camera pitches on X
                rotationAmount = lookInput.x * rotationSpeed * Time.deltaTime;
                camUp = lookInput.y * rotationSpeed * Time.deltaTime;

                camsides += rotationAmount;
                camsides = Mathf.Clamp(camsides, -70f, 70f);

                camUpDown -= camUp;
                camUpDown = Mathf.Clamp(camUpDown, -35f, 70f);

                cameraRotator.transform.localRotation = Quaternion.Euler(camUpDown, 0f, 0f);
                transform.localRotation *= Quaternion.Euler(0f, rotationAmount, 0f);
            }
        }

        // Top-down mode: lock the player's body rotation to the zone's "north" direction
        // set by NorthInfo.cs so movement stays aligned to the isometric view.
        if (isTopDown && canMove)
        {
            transform.rotation = Quaternion.Euler(tempNorth);
            return;
        }
    }

    /// <summary>
    /// Applies a vertical impulse to velocity to launch the player upward.
    /// Called by OnJump() when isGrounded is true.
    /// Notifies PlayerAnimManager.Jumping() for animation playback.
    /// The impulse magnitude uses the standard kinematic formula:
    ///   v = sqrt(h * 2 * g)   where h = jumpHeight, g = gravity.
    /// </summary>
    private void Jump()
    {
        velocity = transform.up * Mathf.Sqrt(jumpHeight * 2f * gravity);
        isGrounded = false;
        playerAnimManager.Jumping();
    }

    /// <summary>
    /// Applies a boosted vertical impulse for the mid-air second jump.
    /// Called by OnJump() when airborne and canDoubleJump is true.
    /// Consumes canDoubleJump (reset on landing in CheckGroundStatus).
    /// Spawns doubleJumpFx at the player's position if assigned.
    /// </summary>
    private void DoubleJump()
    {
        velocity = transform.up * Mathf.Sqrt(jumpHeight * doublejumpMult * 2f * gravity);

        canDoubleJump = false; // Prevent a third jump until grounded again

        if (doubleJumpFx != null)
        {
            Instantiate(doubleJumpFx, transform.position, transform.rotation);
        }
    }
    #endregion

    #region State Calculations

    /// <summary>
    /// Calculates the player's movement speed from world position change each
    /// FixedUpdate, maintains a rolling average over speedSampleCount samples,
    /// and stores the result in currentSpeed for the animator.
    /// Immediately returns 0 and clears the sample queue if there is no input,
    /// so idle-while-being-pushed does not report movement speed.
    /// Called in FixedUpdate() for frame-rate-independent accuracy.
    /// </summary>
    void CalculateSpeed()
    {
        if (moveInput == Vector2.zero)
        {
            currentSpeed = 0f;
            speedSamples.Clear();
            previousPosition = transform.position;
            return;
        }

        float distance = Vector3.Distance(transform.position, previousPosition);
        float speed = distance / Time.deltaTime;

        speedSamples.Enqueue(speed);

        // Keep the queue at the configured window size
        if (speedSamples.Count > speedSampleCount)
            speedSamples.Dequeue();

        // Average all samples for the smoothed speed
        float avg = 0f;
        foreach (float s in speedSamples) avg += s;

        currentSpeed = avg / speedSamples.Count;
        previousPosition = transform.position;
    }

    /// <summary>
    /// Determines whether the player is grounded by:
    ///   1. Physics.CheckSphere at the groundCheck position.
    ///   2. A fallback downward raycast if the sphere misses (handles slopes and
    ///      edges where the sphere may clip through).
    ///   3. A "coyote time" delay (groundedDelay) before clearing isGrounded,
    ///      so the player can jump for a short window after walking off a ledge.
    ///
    /// On grounding: resets fall velocity to a small negative value (keeps the
    /// capsule on the surface) and restores canDoubleJump.
    /// Calls PlayerAnimManager.Grounded() or NotGrounded() each frame to drive
    /// landing/airborne animations.
    /// Called by Update() every frame.
    /// </summary>
    private void CheckGroundStatus()
    {
        bool iscurrentGrounded =
            Physics.CheckSphere(groundCheck.position, groundDistance, groundMask);

        // Supplementary raycast for slopes and narrow ledges the sphere might miss
        if (!iscurrentGrounded)
        {
            iscurrentGrounded =
                Physics.Raycast(groundCheck.position, -transform.up,
                                groundDistance + 0.5f, groundMask);
        }

        if (iscurrentGrounded)
        {
            elapseSinceGroundLost = 0f;
            isGrounded = true;
        }
        else
        {
            elapseSinceGroundLost += Time.deltaTime;
            // Only mark not-grounded after the coyote window expires
            if (elapseSinceGroundLost >= groundedDelay)
                isGrounded = false;
        }

        // When landing: kill downward velocity and restore double jump
        if (isGrounded && Vector3.Dot(velocity, -transform.up) > 0)
        {
            velocity = -transform.up * 2f; // Small constant push keeps capsule glued to surface
            canDoubleJump = true;
        }

        if (isGrounded) playerAnimManager?.Grounded();
        else playerAnimManager?.NotGrounded();
    }

    /// <summary>
    /// Unity Input System callback for the Pause action.
    /// Finds the Canvas in the scene and calls PauseMenu.PauseGame() on it.
    /// </summary>
    public void PauseGame(InputAction.CallbackContext context)
    {
        canvas = GameObject.Find("Canvas");

        if (context.action.triggered && canvas != null)
        {
            PauseMenu pauseMenu = canvas.GetComponent<PauseMenu>();
            pauseMenu.PauseGame();
        }
    }
    #endregion

    #region Called Coroutines

    /// <summary>
    /// Smoothly rotates skinRotator toward a target in standard (non-top-down) mode.
    /// Runs for up to 10 Slerp steps or until the angle is within 0.1°, then snaps.
    /// Sets isAutorotating to block manual rotation during the snap, then releases
    /// it after a cooldown so the player can rotate freely again.
    /// Called by OnAttack() when isTopDown is false.
    /// </summary>
    /// <param name="target">The enemy transform to rotate toward. If null, does nothing.</param>
    /// <param name="cooldown">Seconds after the snap before canRotateToAim is restored.</param>
    private IEnumerator RotateTowardsTarget(Transform target, float cooldown)
    {
        if (target != null)
        {
            Vector3 direction = (target.position - transform.position).normalized;

            // Convert the world direction into the player's local space so the
            // angle is relative to the current body orientation
            Vector3 localDirection = transform.InverseTransformDirection(direction);

            float targetAngle = Mathf.Atan2(localDirection.x, localDirection.z) * Mathf.Rad2Deg;

            Quaternion lookRotation = Quaternion.Euler(0, targetAngle, 0);

            int rotatorSteps = 0;
            while (Quaternion.Angle(skinRotator.localRotation, lookRotation) > 0.1f &&
                   rotatorSteps <= 10)
            {
                if (target == null) break;

                isAutorotating = true; // Block MovePlayer from overriding the rotation
                skinRotator.localRotation = Quaternion.Slerp(
                    skinRotator.localRotation,
                    lookRotation,
                    Time.deltaTime * rotationSpeed
                );

                rotatorSteps++;
                yield return null;
            }

            skinRotator.localRotation = lookRotation; // Snap to final angle
            yield return new WaitForSeconds(0.5f);

            canRotateToAim = false;
            isAutorotating = false;

            yield return new WaitForSeconds(cooldown);
            canRotateToAim = true;
            targettedMob = null; // Clear target after cooldown
        }
    }

    /// <summary>
    /// Smoothly rotates skinRotator toward a target in top-down isometric mode.
    /// Projects the direction onto the gravity plane to avoid unwanted pitch
    /// when the target is at a different elevation. Otherwise functions the same
    /// as RotateTowardsTarget but uses world-space rotation instead of local.
    /// Called by OnAttack() when isTopDown is true.
    /// </summary>
    /// <param name="target">The enemy transform to rotate toward. If null, yields immediately.</param>
    /// <param name="cooldown">Seconds before canRotateToAim is restored after the snap.</param>
    private IEnumerator RotateTowardsTopDown(Transform target, float cooldown)
    {
        if (target == null) yield break;

        Vector3 direction = (target.position - transform.position).normalized;

        // Remove the vertical component so the character stays flat in top-down view
        Vector3 projectedDirection =
            Vector3.ProjectOnPlane(direction, transform.up).normalized;

        Quaternion lookRotation = Quaternion.LookRotation(projectedDirection, transform.up);

        int rotatorSteps = 0;
        while (Quaternion.Angle(skinRotator.rotation, lookRotation) > 0.1f &&
               rotatorSteps <= 10)
        {
            if (target == null) break;

            isAutorotating = true;
            skinRotator.rotation = Quaternion.Slerp(
                skinRotator.rotation,
                lookRotation,
                Time.deltaTime * rotationSpeed
            );

            rotatorSteps++;
            yield return null;
        }

        skinRotator.rotation = lookRotation; // Snap to final angle

        canRotateToAim = false;
        isAutorotating = false;
        targettedMob = null;
        yield return new WaitForSeconds(cooldown);
        canRotateToAim = true;
    }

    /// <summary>
    /// Delegates to MobDetector.DetectClosestMob() to find the nearest enemy
    /// and write its transform to targettedMob. Called by OnAttack() so that
    /// the attack rotation coroutines and the animator have a target.
    /// </summary>
    public void DetectnAttack()
    {
        mobDetector.DetectClosestMob(skinRotator);
    }
    #endregion

    /// <summary>
    /// Temporarily freezes movement and optionally gravity for 0.5 seconds.
    /// Used by NorthInfo.cs when the player enters a gravity-flip zone so the
    /// rotation animation can play without the player sliding off the trigger.
    ///
    ///   - canMove is always set to false for the duration.
    ///   - canFall is set to false only when freezeGravity is true, preventing
    ///     the player from falling during the zone transition.
    ///
    /// Called by NorthInfo.OnTriggerEnter().
    /// </summary>
    /// <param name="freezeGravity">
    /// When true, gravity is also suspended during the freeze window.
    /// </param>
    public IEnumerator GravityFreeze(bool freezeGravity = false)
    {
        isGrounded = true;
        if (freezeGravity) canFall = false;
        canMove = false;

        yield return new WaitForSeconds(0.5f);

        canMove = true;
        if (freezeGravity) canFall = true;
        isGrounded = false;
    }

    /// <summary>
    /// Initiates a temporary speed reduction. Blocks stacking: if a slow is
    /// already in progress (slowroutine != null), returns immediately.
    /// Delegates the actual slow timing to the Slowdown() coroutine.
    ///
    /// Called by PlayerHealth.TakeDamage() whenever the player is hit.
    /// </summary>
    /// <param name="duration">Seconds to remain at the reduced speed.</param>
    /// <param name="slowMultiplier">
    /// Fraction of original speed applied during the slow (e.g. 0.5 = half speed).
    /// </param>
    /// <param name="recoverTime">
    /// Seconds over which speed linearly recovers from slowMultiplier back to 1.
    /// </param>
    /// <param name="cooldowntime">
    /// Seconds to wait after full recovery before allowing another slow to begin.
    /// </param>
    public void ApplySlow(float duration, float slowMultiplier, float recoverTime, float cooldowntime)
    {
        float originalSpeed = playerSpeed;
        if (slowroutine != null)
        {
          Debug.Log("me la paras");
            return; // A slow is already active — do not stack
        }
        slowroutine = StartCoroutine(Slowdown(duration, slowMultiplier, recoverTime, cooldowntime));
    }

    /// <summary>
    /// Coroutine body for the speed-slow effect:
    ///   1. Applies the slow immediately (playerSpeed * slowMultiplier).
    ///   2. Triggers the hit animation via PlayerAnimManager.Hit().
    ///   3. Waits for the slow duration.
    ///   4. Linearly recovers playerSpeed over recoverTime.
    ///   5. Snaps to tempPlayerSpeed to guarantee exact restoration.
    ///   6. Waits the cooldown, then clears slowroutine so new slows are allowed.
    ///
    /// Started by ApplySlow(). References slowroutine to self so ApplySlow()
    /// knows a slow is active while this coroutine runs.
    /// </summary>
    private IEnumerator Slowdown(float duration, float slowMultiplier, float recoverTime, float cooldowntime)
    {
        float originalSpeed = playerSpeed;

        // Apply the speed reduction immediately
        playerSpeed = originalSpeed * slowMultiplier;
        playerAnimManager.Hit(); // Trigger hit-reaction animation

        // Hold the slow for the specified duration
        yield return new WaitForSeconds(duration);

        float elapsed = 0f;

        // Smooth linear recovery from reduced speed back to original
        while (elapsed < recoverTime)
        {
            elapsed += Time.deltaTime;

            float t = elapsed / recoverTime;
            playerSpeed = Mathf.Lerp(originalSpeed * slowMultiplier, originalSpeed, t);

            yield return null;
        }

        // Guarantee exact restoration to avoid floating-point drift
        playerSpeed = tempPlayerSpeed;
        yield return new WaitForSeconds(cooldowntime);
        slowroutine = null; // CRITICAL: clears the lock so future slows are accepted

        Debug.Log("me la paraste");
    }

    /// <summary>
    /// Adjusts the CharacterController's slopeLimit for gravity zones. At angles
    /// that are not multiples of 90° the default slope limit would cause the
    /// player to slide on valid surfaces; setting it to 0 disables the check.
    /// The original limit is restored for standard (0°/90°/180°/270°) orientations.
    ///
    /// Called by NorthInfo after a gravity rotation animation completes.
    /// </summary>
    /// <param name="isNonStandard">
    /// True when the current gravity orientation is not a clean 90° multiple.
    /// </param>
    public void SetSlopeLimitForGravity(bool isNonStandard)
    {
        playerController.slopeLimit = isNonStandard ? 0f : originalSlopeLimit;
    }
}
