using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using System.Collections;
using UnityEngine;
using System.Linq;

public class Player : MonoBehaviourPunCallbacks, IPunInstantiateMagicCallback
{
    #region Movement Settings
    [Header("Movement Settings")]
    public float moveSpeed = 5f;
    public float swimSpeed = 3f;
    public float rotationSpeed = 10f;
    public float gravity = -9.81f;
    public float swimUpForce = 5f;

    public float sinkSpeed = -0.3f; //가라앉는 속도

    [Header("Step Up")]
    public PlayerStepUp stepUp;

    private Vector3 initialPosition;
    private Rigidbody rb;
    private bool canContinueSwimUp;
    private bool isPhysicsLocked;
    private RigidbodyConstraints constraintsBeforePhysicsLock;

    private GameObject otherPlayer;
    private float pushRadius = 1.0f; //플레이어 끼리 미는 판정 거리
    private float pushForce = 3f; //플레이어끼리 미는 판정 힘
    #endregion

    #region Camera Settings
    [Header("Camera")]
    public FirstViewCamera firstViewCamera;
    public bool canMoveCamera = true;
    #endregion

    #region Environment Controllers
    [Header("Water & Visuals")]
    public UnderwaterVisualController visualController;
    public BuoyancyController buoyancyController;
    #endregion

    #region Animation
    [Header("Animation")]
    public Animator animator;

    public EngineerAnimator thirdViewAnimator;
    #endregion

    #region Player States & Layers
    [Header("States")]

    public bool isMoving; //Condition으로 옮기려 했으나 Player에 연계되는 메서드가 많아 보류
    public bool isRunning; //위와 동일

    public Condition condition;

    public float runSpeedMultiply = 3f;

    public LayerMask groundLayer;
    public LayerMask waterLayer;
    public float checkDistance = 2f;
    #endregion

    #region Job Data
    public JobData currentJob;
    public JobData[] allJobs;
    public JobType CurrentJobType => currentJob != null ? currentJob.jobType : default;
    public static Player localPlayer; // **유지**
    private string initialJobType = "";
    #endregion

    #region Able Only Player
    //플레이어일 때 활성화
    public GameObject PlayerCanvas;
    public GameObject FirstViewLook;

    //다른 플레이어일 때 활성화
    public GameObject ThirdViewLook;

    private float syncTimer;
    #endregion

    #region Unity Callbacks(Awake, Start...)
    private void Awake()
    {
        rb = GetComponent<Rigidbody>();
        if (stepUp == null) stepUp = GetComponent<PlayerStepUp>();
        animator = GetComponent<Animator>();
        thirdViewAnimator = GetComponent<EngineerAnimator>();
        rb.useGravity = false;
        rb.constraints = RigidbodyConstraints.FreezeRotation;

        if (photonView.IsMine)
        {
            localPlayer = this;
            Inventory inventory = FindAnyObjectByType<Inventory>();
            if (inventory != null)
                inventory.player = this;
        }

        if (condition == null) condition = GetComponent<Condition>();
        condition.SetCondition(this);
    }

    private void Start()
    {
        firstViewCamera.SetupLocalPlayerCamera();

        if (photonView.IsMine)
        {
            PlayerCanvas.SetActive(true);
            FirstViewLook.SetActive(true);
            ThirdViewLook.SetActive(false);

            // 초기 직업 적용 (OnPhotonInstantiate에서 설정된 initialJob 사용)
            if (!string.IsNullOrEmpty(initialJobType))
            {
                SetJob(initialJobType);
                // JobIndex 속성 덕분에 아래 로직은 SetJob 내부에서 CustomProperties를 사용하는 것으로 대체될 수 있습니다.
                // PhotonNetwork.LocalPlayer.SetCustomProperties(new ExitGames.Client.Photon.Hashtable { { "JobIndex", initialJob } }); 
            }

            RaycastInteract raycastInteract = GetComponent<RaycastInteract>();
            if (raycastInteract != null) raycastInteract.enabled = true;

            StartCoroutine(condition.getHungry());

            DisableLocalShadowCasting();
        }
    }

    private void Update()
    {
        if (photonView.IsMine && PhotonNetwork.InRoom)
        {
            syncTimer += Time.deltaTime;
            // 1초마다 전송하여 마스터 클라이언트의 SaveManager가 캐시하도록 함
            if (syncTimer >= 1f)
            {
                syncTimer = 0f;
                SendStateToMaster();
            }
        }

        if (photonView.IsMine)
        {
            //stateMachine.currentState.Update();

            if (Input.GetMouseButtonDown(0)) //공격 애니메이션 출력은 별개의 스크립트/메서드해서 할듯
            {
                //stateMachine.ChangeState(new PlayerAttackState(this, stateMachine));
                Attack(1f);
            }

            if (canMoveCamera)
                firstViewCamera.RotateView();

            bool grounded = IsGrounded();

            if (Input.GetKeyDown(KeyCode.Space))
            {
                // 땅에 있을 때만 점프
                if (grounded)
                {
                    Jump();
                }

                // 점프 여부와 상관없이 '스페이스바 누르기' 퀘스트 카운트를 1 올림
                QuestManager.Instance?.ReportObjectiveProgress(ObjectiveType.PressKey, 1);
            }
            /*
            if (!grounded && !isJumping)
            {
                rb.AddForce(Vector3.down * 20f, ForceMode.Acceleration);
                //isJumping = true; //부하를 줄이기 + 어색함을 줄이기 위해 위해 상시 적용을 피하고 싶은데 지금으로선 달리 방법이 없다..
            }
            */ 
            useOxygen();
        }

    }
    // 물 감지와 스태미나 회복은 유지하고 물리 잠금 중에는 이동·중력·밀어내기를 생략합니다.
    private void FixedUpdate()
    {
        if (!photonView.IsMine)
        {
            rb.linearVelocity = Vector3.zero; //부들대는 현상 제거용
            return;
        }

        if (buoyancyController != null)
        {
            buoyancyController.RefreshWaterState(rb.position);
            SetUnderwater(buoyancyController.IsInWater());
        }

        if (!isPhysicsLocked)
        {
            if (condition.isUnderwater)
                SwimMove();
            else
                GroundMove();
        }

        if (!photonView.IsMine || !condition.CanAct(false, true, true)) return;

        condition.Run();

        if (!isPhysicsLocked) HandlePlayerPushing();
        //condition.restoreBreath();
    }

    // 비활성화 시 물리 제한을 복구하고 상승/부유 이력과 Photon 콜백을 정리합니다.
    public override void OnDisable()
    {
        SetPhysicsLocked(false);
        canContinueSwimUp = false;
        buoyancyController?.ResetWaterState();
        base.OnDisable();
    }

    public void StopPhysics()
    {
        isMoving = false;
    }

    // 소유자의 물리 이동을 고정하며 해제 시 잠금 전에 사용하던 제한을 정확히 복구합니다.
    public void SetPhysicsLocked(bool locked)
    {
        if (rb == null || isPhysicsLocked == locked || (locked && !photonView.IsMine)) return;
        if (locked)
        {
            constraintsBeforePhysicsLock = rb.constraints;
            rb.constraints |= RigidbodyConstraints.FreezePosition;
            isMoving = false;
            isRunning = false;
            if (thirdViewAnimator != null)
            {
                thirdViewAnimator.SetMove(false, false);
                thirdViewAnimator.RequestSetMoveState(false, false);
            }
        }
        else rb.constraints = constraintsBeforePhysicsLock;
        rb.linearVelocity = Vector3.zero;
        rb.angularVelocity = Vector3.zero;
        isPhysicsLocked = locked;
    }

    private void OnCollisionEnter(Collision collision)
    {
        if (!photonView.IsMine) return;

        if (collision.gameObject.CompareTag("Ground"))
        {

            condition.onGround = true;
            thirdViewAnimator.RequestSetAirState(false);
        }        
    }

    private void OnCollisionExit(Collision collision)
    {
        if (!photonView.IsMine) return;

        if (collision.gameObject.CompareTag("Ground"))
        {
            condition.onGround = false;
            thirdViewAnimator.RequestSetAirState(true);

        }
    }
    #endregion


    #region Movement Methods
    /// <summary>
    /// 물리 잠금이 없고 행동 가능한 플레이어에게만 지상 점프를 적용합니다.
    /// </summary>
    private void Jump()
    {
        if (isPhysicsLocked || !condition.CanAct(false, true, false)) return;

        //isJumping = true;
        condition.onGround = false; // 점프 즉시 Step-up이 다시 발동하지 않도록 지면 상태를 먼저 해제합니다.
        rb.linearVelocity = new Vector3(rb.linearVelocity.x, 5f, rb.linearVelocity.z);
        thirdViewAnimator.RequestSetJumpState(true);
    }

    private void GroundMove()
    {
        Vector3 input;
        if (condition.CanAct(true, true, false)) input = new Vector3(Input.GetAxis("Horizontal"), 0f, Input.GetAxis("Vertical")).normalized;
        else input = Vector3.zero;


        if (input.magnitude >= 0.1f)
        {
            Vector3 moveDir = Quaternion.Euler(0, firstViewCamera.cameraTransform.eulerAngles.y, 0) * input;
            // 낮은 턱을 감지하면 이동 속도를 적용하기 전에 먼저 발 높이를 보정합니다.
            bool steppedUp = stepUp != null && stepUp.TryStepUp(moveDir, IsGrounded());

            Vector3 targetVelocity = moveDir * moveSpeed * (isRunning ? runSpeedMultiply : 1f);
            targetVelocity.y = steppedUp ? 0f : rb.linearVelocity.y + gravity * Time.fixedDeltaTime;

            rb.linearVelocity = targetVelocity;
            isMoving = true; //Run 메서드와 연계
            thirdViewAnimator.RequestSetMoveState(true, isRunning);
        }
        else
        {
            rb.linearVelocity = new Vector3(0, rb.linearVelocity.y + gravity * Time.fixedDeltaTime, 0);
            isMoving = false;
            thirdViewAnimator.RequestSetMoveState(false, false);
        }

    }

    // 수평 이동을 유지하면서 직접 상승, 잠수, 자동 부상, 수면 유지의 우선순위를 적용합니다.
    private void SwimMove()
    {
        // 1. 앞뒤좌우 (수평) 입력 계산
        Vector3 input;
        if (condition.CanAct(true, true, false)) input = new Vector3(Input.GetAxis("Horizontal"), 0f, Input.GetAxis("Vertical")).normalized;
        else input = Vector3.zero;

        Vector3 moveDir = Quaternion.Euler(0, firstViewCamera.cameraTransform.eulerAngles.y, 0) * input;

        // 일단 수평 이동 속도만 적용
        Vector3 targetVelocity = moveDir * swimSpeed;
        targetVelocity.y = rb.linearVelocity.y;

        bool automaticRise = !condition.CanAct(false, true, false);
        targetVelocity.y = CalculateSwimVerticalVelocity(
            Input.GetKey(KeyCode.Space), Input.GetKey(KeyCode.LeftControl), automaticRise,
            Time.fixedDeltaTime, out float verticalInput);

        rb.linearVelocity = targetVelocity;

        // 애니메이션 처리
        if (input == Vector3.zero && verticalInput == 0)
        {
            thirdViewAnimator.RequestSetMoveState(false, false);
        }
        else
        {
            thirdViewAnimator.RequestSetMoveState(true, isRunning);
        }

    }


    // 입력으로 인한 상승/잠수와 빈사 자동 부상을 분리하고, 무입력 수면 침강을 방지합니다.
    private float CalculateSwimVerticalVelocity(bool spaceHeld, bool descendHeld, bool automaticRise,
        float deltaTime, out float verticalInput)
    {
        verticalInput = 0f;
        float currentSpeed = rb.linearVelocity.y;
        bool headInWater = buoyancyController != null && buoyancyController.IsHeadInWater();
        bool floating = buoyancyController != null && buoyancyController.IsSurfaceFloating();

        if (automaticRise || !spaceHeld || descendHeld)
            canContinueSwimUp = false;
        else if (headInWater && !floating)
            canContinueSwimUp = true;

        if (!automaticRise && descendHeld)
        {
            buoyancyController?.StopSurfaceFloating(true);
            verticalInput = -1f;
            return -swimSpeed;
        }

        if (!automaticRise && spaceHeld && canContinueSwimUp)
        {
            buoyancyController?.StopSurfaceFloating(false);
            verticalInput = 1f;
            return swimUpForce;
        }

        // 빈사 상태는 잠수 이력을 해제하고 수면에 닿으면 상승 대신 부유합니다.
        if (automaticRise)
            buoyancyController?.AllowSurfaceCapture();

        if (buoyancyController != null
            && buoyancyController.TryGetSurfaceVelocity(currentSpeed, deltaTime, out float surfaceVelocity))
            return surfaceVelocity;

        if (automaticRise)
        {
            verticalInput = 1f;
            return swimUpForce;
        }

        if (buoyancyController == null) return currentSpeed;
        if (headInWater) return sinkSpeed;

        // 수면 진입 전 낙하는 기존처럼 감속하고, 잠수 직후에는 부유 재진입 없이 하강합니다.
        return currentSpeed < -1f ? Mathf.Lerp(currentSpeed, 0f, deltaTime * 5f) : sinkSpeed;
    }

    // 네트워크 생성 위치와 직업을 적용하고 이전 수면 및 상승 이력을 초기화합니다.
    public void OnPhotonInstantiate(PhotonMessageInfo info)
    {
        object[] data = photonView.InstantiationData;
        if (data == null || data.Length < 2)
        {
            Debug.LogWarning($"[{photonView.Owner.NickName}] InstantiationData가 비어있습니다.");
            return;
        }

        Vector3 spawnPos = (Vector3)data[0];
        string jobType = (string)data[1];

        // 위치 초기화
        canContinueSwimUp = false;
        buoyancyController?.ResetWaterState();
        transform.position = spawnPos;

        if (rb != null)
        {
            rb.position = spawnPos;
            rb.linearVelocity = Vector3.zero; // Rigidbody 초기화
            rb.angularVelocity = Vector3.zero;
        }

        // 직업 정보 적용
        if (!string.IsNullOrEmpty(jobType))
        {
            initialJobType = jobType;
            currentJob = allJobs.FirstOrDefault(j => j.jobType.ToString() == jobType);
            if (currentJob != null)
                Debug.Log($"[{photonView.Owner.NickName}] 초기 직업 설정 완료: {currentJob.jobName}");
            else
                Debug.LogWarning($"[{photonView.Owner.NickName}] 유효하지 않은 JobType: {jobType}");
        }

        // 내 로컬 플레이어일 때만 카메라와 UI 활성화
        if (photonView.IsMine)
        {
            if (PlayerCanvas != null) PlayerCanvas.SetActive(true);
            if (FirstViewLook != null) FirstViewLook.SetActive(true);
            if (ThirdViewLook != null) ThirdViewLook.SetActive(false);

            Debug.Log($"[{PhotonNetwork.LocalPlayer.NickName}] 내 로컬 플레이어 카메라 활성화");
        }
        else
        {
            if (PlayerCanvas != null) PlayerCanvas.SetActive(false);
            if (FirstViewLook != null) FirstViewLook.SetActive(false);
            if (ThirdViewLook != null) ThirdViewLook.SetActive(true);
        }

        Debug.Log($"[{photonView.Owner.NickName}] 스폰 완료 - 위치: {spawnPos}, JobType: {jobType}");
    }

    /// <summary>
    /// 빈사 상태가 아닐 때만 공격 동작과 공격 지연을 시작합니다.
    /// </summary>
    public void Attack(float duration = 0.5f)
    {
        if (!condition.CanAct(false, true, false)) return;
        if (condition.GetIsBusy()) return;
        //condition.SetInteractable(); //1회용 허가증 발행
        if (condition.BusyCoroutine != null) StopCoroutine(condition.BusyCoroutine); //공격 딜레이
        condition.BusyCoroutine = StartCoroutine(condition.workRoutine(duration));
        thirdViewAnimator.RequestSetAttackState(0);

    }
    #endregion

    #region Water & Ground Check

    public bool IsGrounded()
    {
        return condition.onGround;
    }

    // 몸의 수중 상태를 애니메이션에 전달하고 물 밖에서는 수면 이동 이력을 해제합니다.
    private void SetUnderwater(bool underwater)
    {
        if (!photonView.IsMine || condition.isUnderwater == underwater) return;

        condition.isUnderwater = underwater;

        if (!underwater)
        {
            // 물 밖으로 완전히 나온 뒤에는 다음 상승 입력을 다시 물속에서 시작해야 합니다.
            canContinueSwimUp = false;
            buoyancyController?.ResetWaterState();
        }
        /*
        if (underwater)
        {
            StartCoroutine(condition.useOxygen());
        }
        else
        {
            StopCoroutine(condition.useOxygen());
        }
        */

        thirdViewAnimator.RequestSetWaterState(underwater);
    }

    private void useOxygen()
    {
        if (photonView.IsMine)
        {
            if (condition.GetHeadUnderwaterState())
            {
                condition.useOxygen(Time.deltaTime);
            }
            else
            {
                condition.ResetOxygenTickTimer();
                condition.restoreBreath(Time.deltaTime * 10f); // 원하면 자연회복도 dt 기반으로
            }
        }
    }

    #endregion

    #region Save & Sync Methods
    private long inventorySequence;

    // 전송 순번을 붙여 지연된 인벤토리 패킷이 새 획득 결과를 덮지 않게 합니다.
    public PlayerData ToPlayerData()
    {
        string stableId = GetStablePlayerId(photonView.Owner);

        // 아이템 정보는 Inventory 등 다른 컴포넌트에서 가져와야 합니다. 현재는 빈 배열
        //Item[] currentItems = new Item[0];

        return new PlayerData
        {
            playerId = stableId,
            playerName = photonView.Owner.NickName,
            position = new PlayerLocation(transform.position),
            //items = currentItems,
            items = inventory,
            inventoryActor = photonView.Owner.ActorNumber,
            inventorySequence = NextInventorySequence(),
            jobType = JobType, // 직업이 없으면 -1 반환

            conditionData = condition != null ? condition.ToConditionData() : null
        };
    }

    // 획득 직후 FixedUpdate를 기다리지 않고 인벤토리 복사본을 포함해 상태를 캡처합니다.
    public PlayerData CaptureQuestPlayerState(Inventory source)
    {
        SyncInventory(source.CaptureInventorySnapshot());
        var state = ToPlayerData();
        state.playerId = QuestNetworkBridge.LocalPlayerId;
        return state;
    }

    // 저장 복원이나 같은 Actor 번호 재사용 뒤에도 이전 저장보다 큰 전송 순번을 사용합니다.
    private long NextInventorySequence()
    {
        var saved = SaveManager.Instance.GetCurrentSave()?.players?.FirstOrDefault(p => p.playerId == QuestNetworkBridge.LocalPlayerId);
        if (saved != null) inventorySequence = System.Math.Max(inventorySequence, saved.inventorySequence);
        return ++inventorySequence;
    }

    // SaveManager와 동일한 ID 확인 로직 사용
    private string GetStablePlayerId(Photon.Realtime.Player p)
    {
        if (p == null) return "Unknown";
        // AuthManager 및 SaveManager에서 사용하는 UserId를 사용해야 합니다.
        if (!string.IsNullOrEmpty(p.UserId)) return p.UserId;
        if (p.ActorNumber > 0) return $"Actor_{p.ActorNumber}";
        if (!string.IsNullOrEmpty(p.NickName)) return p.NickName;
        return $"Unknown_{p.ActorNumber}";
    }

    // 플레이어의 현재 상태를 마스터 클라이언트에게 전송하여 SaveManager가 캐시하도록 함 (이벤트 코드 101)
    private void SendStateToMaster()
    {
        if (PhotonNetwork.IsMasterClient)
        {
            // 마스터 클라이언트는 스스로를 캐시에 업데이트합니다.
            SaveManager.Instance?.UpdatePlayerCache(this.ToPlayerData());
            return;
        }

        string inventoryJson = "";
        if (inventory != null)
        {
            inventoryJson = JsonUtility.ToJson(inventory);
        }

        string conditionJson = "";
        if (condition != null)
            conditionJson = JsonUtility.ToJson(condition.ToConditionData());
        else Debug.LogWarning("Condition이 Null입니다");

        // 마스터 클라이언트가 아닐 때만 이벤트 전송
        object[] content = new object[]
        {
            GetStablePlayerId(PhotonNetwork.LocalPlayer),
            transform.position,
            JobType,
            inventoryJson,
            conditionJson,
            PhotonNetwork.LocalPlayer.ActorNumber,
            NextInventorySequence()
        };

        PhotonNetwork.RaiseEvent(
            eventCode: 101, // SaveManager에서 이 코드를 구독하고 있습니다.
            eventContent: content,
            raiseEventOptions: new Photon.Realtime.RaiseEventOptions
            {
                Receivers = Photon.Realtime.ReceiverGroup.MasterClient
            },
            sendOptions: ExitGames.Client.Photon.SendOptions.SendReliable
        );

    }

    /// <summary>
    /// 사망 패널티 또는 구조 직후 현재 위치와 상태를 저장 캐시에 즉시 동기화합니다.
    /// </summary>
    public void ForceSyncState()
    {
        if (!photonView.IsMine || !PhotonNetwork.InRoom)
        {
            return;
        }

        syncTimer = 0f;
        SendStateToMaster();
    }
    #endregion

    #region Job Assignment
    public string JobType
    {
        get
        {
            if (photonView.Owner.CustomProperties.TryGetValue("JobType", out object val))
                return (string)val ?? "";
            return "";
        }
    }

    // 직업을 설정하고 진행 중인 로컬 퀘스트 및 HUD의 직업 필터를 갱신합니다.
    public void SetJob(string jobType)
    {
        currentJob = allJobs.FirstOrDefault(j => j.jobType.ToString() == jobType);
        if (currentJob == null)
        {
            Debug.LogError("[Player] Invalid JobType: " + jobType);
            return;
        }

        ExitGames.Client.Photon.Hashtable props = new ExitGames.Client.Photon.Hashtable { { "JobType", jobType } };
        PhotonNetwork.LocalPlayer.SetCustomProperties(props);

        Debug.Log($"[Player] Job set: {currentJob.jobName}");
        if (photonView.IsMine && QuestManager.Instance != null && QuestManager.Instance.IsInitialized)
            QuestManager.Instance.RegisterLocalPlayer(this);
    }

    // 저장 위치 복원/리스폰 시 속도와 수면 이력을 초기화하여 이전 물 영역의 영향을 제거합니다.
    public void TeleportTo(Vector3 newPos)
    {
        if (!photonView.IsMine) return;

        canContinueSwimUp = false;
        buoyancyController?.ResetWaterState();
        rb.position = newPos;
        rb.linearVelocity = Vector3.zero; // 순간이동이므로 속도 초기화
        transform.position = newPos;
    }
    // ... (OnPlayerPropertiesUpdate, JobSetting 등 기존 Job 로직 유지) ...
    #endregion

    private void HandlePlayerPushing()
    {
        // pushRadius 반경에 있는 Player 레이어의 모든 콜라이더를 탐색
        // 1 << LayerMask.NameToLayer("Player")는 Player 레이어만 검사하겠다는 비트마스크
        int playerLayerMask = 1 << LayerMask.NameToLayer("Player");
        Collider[] hitColliders = Physics.OverlapSphere(transform.position, pushRadius, playerLayerMask);

        foreach (var hitCollider in hitColliders)
        {
            if (hitCollider.gameObject == gameObject) continue;
            if (!hitCollider.CompareTag("Player")) continue;

            //거리와 방향 계산
            Vector3 otherPosition = hitCollider.transform.position;
            Vector3 direction = transform.position - otherPosition;
            direction.y = 0;

            float distance = direction.magnitude;

            //거리가 0이면(완벽히 겹치면) 방향을 알 수 없어 에러가 나므로 임의의 방향 설정
            if (distance == 0)
            {
                direction = Random.insideUnitSphere;
                direction.y = 0;
                distance = 0.01f;
            }

            //밀어내기 로직
            if (distance < pushRadius)
            {
                //  겹친 만큼의 비율 (0 ~ 1)
                float overlapAmount = 1f - (distance / pushRadius);

                // 겹친 정도가 클수록 더 세게 밀어냄
                Vector3 pushVector = direction.normalized * overlapAmount * pushForce * Time.fixedDeltaTime;

                if (rb != null)
                {
                    rb.MovePosition(rb.position + pushVector);
                }
            }
        }
    }

    InventoryData inventory;

    public void SyncInventory(InventoryData data)
    {
        inventory = data;
    }

    private void DisableLocalShadowCasting() //자신이 조작하는 캐릭터만 그림자 안보이도록 수정
    {
        var renderers = GetComponentsInChildren<Renderer>(true);
        foreach (var r in renderers)
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            // 필요 시:
            // r.receiveShadows = false;
        }
    }
}
