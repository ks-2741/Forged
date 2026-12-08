using UnityEngine;

/// <summary>
/// Put this on the noble prefab. Spawned twice per commission by
/// NobleManager: once in PlacingOrder mode (walks in, announces a
/// multi-item order, leaves), and once in CollectingDelivery mode (walks
/// in days later, waits at the stand while the player hands over each
/// required item one at a time via repeated left-clicks - only one item
/// can be held at once, same as everywhere else in the game - then pays
/// out and leaves once every line is fully delivered).
/// </summary>
public class NobleCustomer : MonoBehaviour, IInteractable
{
    public enum Mode
    {
        PlacingOrder,
        CollectingDelivery
    }

    private enum State
    {
        WalkingToSlot,
        Presenting,
        Waiting,
        Leaving
    }

    [Header("Movement")]
    [SerializeField] private float moveSpeed = 2f;
    [SerializeField] private float arriveThreshold = 0.15f;

    [Header("Turning")]
    [Tooltip("How fast this character turns, in degrees per second.")]
    [SerializeField] private float turnSpeed = 360f;
    [Tooltip("If the model walks sideways or backwards, try 90, -90 or 180.")]
    [SerializeField] private float modelFacingOffset = 0f;

    [Header("Walk Bob (optional)")]
    [Tooltip("The CHILD object holding the mesh. Leave empty for no bob.")]
    [SerializeField] private Transform model;
    [SerializeField] private float bobHeight = 0.06f;
    [SerializeField] private float stepsPerSecond = 2f;

    [Header("Order Display")]
    [Tooltip("Child TextMesh positioned above the noble's head.")]
    [SerializeField] private TextMesh orderText;
    [Tooltip("How long the noble stands and shows the order text before leaving, when Placing an order.")]
    [SerializeField] private float presentDuration = 4f;
    [Tooltip("How long the noble waits at the stand for delivery before giving up, when Collecting.")]
    [SerializeField] private float patienceSeconds = 60f;

    [Header("Payment")]
    [Tooltip("Physical coin pile prefab (needs a MoneyPickup component) spawned once the full order is delivered.")]
    [SerializeField] private GameObject moneyPickupPrefab;

    [Header("Notifications (optional)")]
    [Tooltip("Shown via NotificationBanner.Instance, if one exists in the scene. Leave a message blank to skip that particular notification.")]
    [SerializeField] private string arrivalMessage = "A noble has arrived with a commission!";
    [SerializeField] private string returnMessage = "The noble has returned to collect their order.";
    [SerializeField] private string completeMessage = "Commission complete!";

    [Header("Audio (optional)")]
    [SerializeField] private AudioSource audioSource;
    [SerializeField] private AudioClip arrivalClip;
    [SerializeField] private AudioClip completionClip;

    [Header("Debug")]
    [SerializeField] private bool debugLogging = true;

    private NobleManager manager;
    private Transform standSlot;
    private Transform despawnPoint;
    private Transform moneyDropPoint;
    private NobleOrder order;
    private Mode mode;
    private State state;
    private float timer;
    private int standIndex;
    private bool releaseStandOnDespawn;
    private Camera mainCamera;
    private Vector3 modelRestPosition;
    private float walkTimer;

    public NobleOrder Order => order;

    /// <summary>Called by NobleManager right after Instantiate, for BOTH visits.</summary>
    public void Initialize(NobleManager owningManager, Transform slot, Transform leavePoint, Transform dropPoint, NobleOrder activeOrder, Mode startMode, int assignedStandIndex)
    {
        manager = owningManager;
        standSlot = slot;
        despawnPoint = leavePoint;
        moneyDropPoint = dropPoint;
        order = activeOrder;
        mode = startMode;
        standIndex = assignedStandIndex;
        state = State.WalkingToSlot;
        mainCamera = Camera.main;

        if (model == transform)
        {
            Debug.LogWarning("Model must be a child object, not the character itself. Bob disabled.", this);
            model = null;
        }

        if (model != null)
        {
            modelRestPosition = model.localPosition;
        }

        // Spawn already facing the way they're about to walk.
        Vector3 startDirection = Flatten(standSlot.position - transform.position);
        if (startDirection.sqrMagnitude > 0.001f)
        {
            transform.rotation = FacingRotation(startDirection);
        }

        if (orderText != null)
        {
            orderText.text = "";
        }
    }

    private void LateUpdate()
    {
        // Billboard the text after the body has turned, so it always faces the camera.
        if (orderText != null && mainCamera != null)
        {
            orderText.transform.forward = orderText.transform.position - mainCamera.transform.position;
        }
    }

    private void Update()
    {
        bool isWalking = false;

        switch (state)
        {
            case State.WalkingToSlot:
                isWalking = WalkTowards(standSlot.position);
                if (HasArrived(standSlot.position))
                {
                    Arrive();
                }
                break;

            case State.Presenting:
                FaceStandSlot();
                timer -= Time.deltaTime;
                if (timer <= 0f)
                {
                    // Placing visit finishing normally - the stand stays
                    // reserved for this order, so no release here.
                    if (debugLogging) Debug.Log($"[NobleCustomer] Order #{order.id} placed - leaving until it's due.");
                    Leave();
                }
                break;

            case State.Waiting:
                FaceStandSlot();
                timer -= Time.deltaTime;
                if (timer <= 0f)
                {
                    if (debugLogging) Debug.Log($"[NobleCustomer] Ran out of patience waiting on order #{order.id}.");
                    if (NobleOrderManager.Instance != null)
                    {
                        NobleOrderManager.Instance.AbandonOrder(order);
                    }
                    releaseStandOnDespawn = true;
                    Leave();
                }
                break;

            case State.Leaving:
                isWalking = WalkTowards(despawnPoint.position);
                if (HasArrived(despawnPoint.position))
                {
                    Despawn();
                }
                break;
        }

        UpdateBob(isWalking);
    }

    /// <summary>Turns towards the target, and walks once roughly facing it. Returns true if they moved.</summary>
    private bool WalkTowards(Vector3 target)
    {
        Vector3 flatTarget = new Vector3(target.x, transform.position.y, target.z);
        Vector3 direction = flatTarget - transform.position;

        if (direction.sqrMagnitude > 0.001f)
        {
            Quaternion wanted = FacingRotation(direction);
            TurnTowards(wanted);

            // Still mostly facing the wrong way - finish turning before stepping.
            if (Quaternion.Angle(transform.rotation, wanted) > 45f)
            {
                return false;
            }
        }

        transform.position = Vector3.MoveTowards(transform.position, flatTarget, moveSpeed * Time.deltaTime);
        return true;
    }

    /// <summary>Smoothly turns to match the stand slot's blue (Z) arrow.</summary>
    private void FaceStandSlot()
    {
        Vector3 facing = Flatten(standSlot.forward);
        if (facing.sqrMagnitude > 0.001f)
        {
            TurnTowards(FacingRotation(facing));
        }
    }

    private Quaternion FacingRotation(Vector3 direction)
    {
        return Quaternion.LookRotation(direction) * Quaternion.Euler(0f, modelFacingOffset, 0f);
    }

    private void TurnTowards(Quaternion wanted)
    {
        transform.rotation = Quaternion.RotateTowards(transform.rotation, wanted, turnSpeed * Time.deltaTime);
    }

    private static Vector3 Flatten(Vector3 vector)
    {
        return new Vector3(vector.x, 0f, vector.z);
    }

    private void UpdateBob(bool isWalking)
    {
        if (model == null)
        {
            return;
        }

        if (!isWalking)
        {
            walkTimer = 0f;
            model.localPosition = Vector3.MoveTowards(model.localPosition, modelRestPosition, Time.deltaTime);
            return;
        }

        walkTimer += Time.deltaTime;
        float lift = Mathf.Abs(Mathf.Sin(walkTimer * stepsPerSecond * Mathf.PI)) * bobHeight;
        model.localPosition = modelRestPosition + Vector3.up * lift;
    }

    private bool HasArrived(Vector3 target)
    {
        Vector3 flatTarget = new Vector3(target.x, transform.position.y, target.z);
        return Vector3.Distance(transform.position, flatTarget) <= arriveThreshold;
    }

    private void Arrive()
    {
        if (mode == Mode.PlacingOrder)
        {
            state = State.Presenting;
            timer = presentDuration;
            RefreshOrderText();
            Announce(arrivalMessage, arrivalClip);
            if (debugLogging) Debug.Log($"[NobleCustomer] Presenting order #{order.id}.");
        }
        else
        {
            state = State.Waiting;
            timer = patienceSeconds;
            RefreshOrderText();
            Announce(returnMessage, arrivalClip);
            if (debugLogging) Debug.Log($"[NobleCustomer] Here to collect order #{order.id}.");
        }
    }

    private void RefreshOrderText()
    {
        if (orderText == null || order == null)
        {
            return;
        }

        var sb = new System.Text.StringBuilder();
        sb.Append(mode == Mode.PlacingOrder ? "Commission:\n" : "I need:\n");

        for (int i = 0; i < order.lines.Count; i++)
        {
            NobleOrderLine line = order.lines[i];
            if (line.item == null)
            {
                continue;
            }

            int remaining = line.amount - order.delivered[i];
            if (mode == Mode.PlacingOrder || remaining > 0)
            {
                sb.Append($"{remaining}x {line.item.itemName}\n");
            }
        }

        if (mode == Mode.PlacingOrder)
        {
            sb.Append($"Back in {order.daysRemaining} day(s)");
        }

        orderText.text = sb.ToString();
    }

    public void Interact(GameObject interactor)
    {
        if (mode != Mode.CollectingDelivery || state != State.Waiting)
        {
            if (debugLogging) Debug.Log("[NobleCustomer] Not currently accepting delivery.");
            return;
        }

        Inventory playerHand = interactor.GetComponent<Inventory>();
        if (playerHand == null || !playerHand.IsHolding)
        {
            if (debugLogging) Debug.Log("[NobleCustomer] You need to be holding one of the required items.");
            return;
        }

        int lineIndex = FindOpenLineFor(playerHand.HeldItem);
        if (lineIndex < 0)
        {
            if (debugLogging) Debug.Log($"[NobleCustomer] '{playerHand.HeldItem.itemName}' isn't needed for this order (or it's already fully delivered).");
            return;
        }

        playerHand.ConsumeHeld();
        order.delivered[lineIndex]++;
        if (debugLogging) Debug.Log($"[NobleCustomer] Delivered {order.delivered[lineIndex]}/{order.lines[lineIndex].amount} '{order.lines[lineIndex].item.itemName}' for order #{order.id}.");

        RefreshOrderText();

        if (order.IsFullyDelivered())
        {
            CompleteDelivery();
        }
    }

    private int FindOpenLineFor(ItemData item)
    {
        for (int i = 0; i < order.lines.Count; i++)
        {
            if (order.lines[i].item == item && order.delivered[i] < order.lines[i].amount)
            {
                return i;
            }
        }
        return -1;
    }

    private void CompleteDelivery()
    {
        if (debugLogging) Debug.Log($"[NobleCustomer] Order #{order.id} fully delivered - paying {order.totalPayout}g.");

        SpawnMoneyDrop(order.totalPayout);

        if (NobleOrderManager.Instance != null)
        {
            NobleOrderManager.Instance.CompleteOrder(order);
        }

        if (orderText != null)
        {
            orderText.text = "Excellent work!";
        }

        Announce($"{completeMessage} +{order.totalPayout}g", completionClip);

        releaseStandOnDespawn = true;
        Leave();
    }

    private void SpawnMoneyDrop(int amount)
    {
        if (amount <= 0)
        {
            return;
        }

        if (moneyPickupPrefab == null)
        {
            if (debugLogging) Debug.LogWarning("[NobleCustomer] No Money Pickup Prefab assigned - order completed but no money dropped.");
            return;
        }

        Transform origin = moneyDropPoint != null ? moneyDropPoint : transform;
        GameObject instance = Instantiate(moneyPickupPrefab, origin.position, origin.rotation);

        MoneyPickup pickup = instance.GetComponent<MoneyPickup>();
        if (pickup != null)
        {
            pickup.Initialize(amount);
        }
        else if (debugLogging)
        {
            Debug.LogWarning("[NobleCustomer] Money Pickup Prefab has no MoneyPickup component.");
        }
    }

    private void Announce(string message, AudioClip clip)
    {
        if (!string.IsNullOrEmpty(message) && NotificationBanner.Instance != null)
        {
            NotificationBanner.Instance.Show(message);
        }

        if (audioSource != null && clip != null)
        {
            audioSource.PlayOneShot(clip);
        }
    }

    /// <summary>Sends the noble walking off to despawn, regardless of current state (unless already leaving).</summary>
    public void Leave()
    {
        if (state == State.Leaving)
        {
            return;
        }

        state = State.Leaving;
    }

    private void Despawn()
    {
        // Release happens here (not the moment the order concluded) so the
        // stand doesn't free up for a brand new commission until this noble
        // has actually walked off and out of the way.
        if (releaseStandOnDespawn && manager != null)
        {
            manager.ReleaseStand(standIndex, order);
        }

        Destroy(gameObject);
    }
}