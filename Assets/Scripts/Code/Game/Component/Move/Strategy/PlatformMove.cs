using System;
using UnityEngine;

namespace TaoTie
{
    public class PlatformMove: MoveStrategy<ConfigPlatformMove>,IMoveStrategy<SceneGroup>
    {
        /// <summary>
        /// UseMoveComponent 点需要把 CharacterInput 留给实体自己的 MoveComponent 消费，
        /// 此时不能屏蔽 MoveComponent.UpdateInternal；旧通道仍由 PlatformMove 直接写 Position。
        /// </summary>
        public override bool OverrideUpdate => !driveByMoveComponent;
        /// <summary>
        /// 可为空，为空路径表示世界坐标
        /// </summary>
        private SceneGroup sceneGroup;
        public bool IsStart { get; private set; }
        
        public bool IsPause { get; private set; }
        
        public delegate void OnMoveStateChangeDelegate(bool isStart);
        public event OnMoveStateChangeDelegate onMoveStateChange; 
        
        private ConfigRoute route;
        
        #region 移动相关参数

        /// <summary>
        /// 下一个或这一个（抵达后等待中）路径点
        /// </summary>
        public ConfigWaypoint NextTarget
        {
            get
            {
                if (this.n >= this.targets.Length)
                {
                    var sceneGroupActor = this.parent.GetComponent<SceneGroupActorComponent>();
                    if (sceneGroupActor == null)
                    {
                        Log.Error($"路径内部错误! 请策划检查配置  routeId={route.LocalId}");
                    }
                    else
                    {
                        Log.Error($"路径内部错误! 请策划检查配置  SceneGroupId={sceneGroupActor.SceneGroup.Config.Id} " +
                                  $"actor={sceneGroupActor.LocalId} routeId={route.LocalId}");
                    }

                    return this.targets[this.targets.Length - 1];
                }

                return this.targets[this.n];
            }
        }

        /// <summary>开启移动的时间</summary>
        private float beginTime;

        /// <summary>当前路径点的开始时间</summary>
        private float startTime { get; set; }

        /// <summary>上次Update的开始时间</summary>
        private float updateTime { get; set; }

        /// <summary>开启移动协程的Unit的位置</summary>
        private Vector3 startPos;

        /// <summary> 移动速度 m/s </summary>
        private float speed;

        /// <summary> 当前移动会耗时多久 </summary>
        private float needTime;

        /// <summary> 路径点 </summary>
        private ConfigWaypoint[] targets
        {
            get
            {
                if (routeType != RouteType.Reciprocate || !isBack)
                    return route.Points;
                return backPoints;
            }
        }

        /// <summary> 记录到达第几个路径点 </summary>
        private int n;

        /// <summary> 到达下一个目标点后等待时间 </summary>
        private float waitTime;

        /// <summary> 到达下一个目标点后是否一直等待 </summary>
        private bool reachStop;

        /// <summary> 到达下一个目标点后是否广播 </summary>
        private bool hasReachEvent;

        /// <summary> 是否允许移动 </summary>
        private bool enable;

        /// <summary> 是否需要广播角色靠近事件 </summary>
        private bool hasAvatarNearEvent;

        #endregion

        #region MoveComponent 驱动通道（UseMoveComponent）

        /// <summary>当前点是否交给实体自身 MoveComponent 驱动</summary>
        private bool driveByMoveComponent;
        /// <summary>当前点是否已进入到达范围</summary>
        private bool arrived;
        private float arriveTime;
        /// <summary>上一帧指向目标点的向量，用于检测单帧越过目标点</summary>
        private Vector3 lastToTarget;
        /// <summary>路线未配 ArriveRange 时，MoveComponent 通道的兜底到达半径</summary>
        private const float MoveComponentArriveRange = 0.25f;
        /// <summary>接管前 CharacterInput.RotateSpeed 的原值（&lt;0 表示未接管）</summary>
        private float driveRotateSpeed = -1f;

        #endregion

        #region 路径类型相关参数

        /// <summary>
        /// 路径类型
        /// </summary>
        private RouteType routeType;

        /// <summary>
        /// 判定抵达的距离
        /// </summary>
        private float sqlArriveRange;

        /// <summary>
        /// 来回类型路径是否是返回
        /// </summary>
        private bool isBack;

        /// <summary>
        /// 返回时的路径
        /// </summary>
        private ConfigWaypoint[] backPoints;

        #endregion

        #region 旋转参数

        private RotType rotType;

        /// <summary> 等待结束时方向 </summary>
        private Quaternion rotRoundLeaveDir;

        /// <summary> 等待开始时方向 </summary>
        private Quaternion rotRoundReachDir;

        /// <summary> 旋转时围绕的轴 </summary>
        private Vector3 axis;

        /// <summary> 移动转向速度 度/s </summary>
        private float moveAngularSpeed;

        /// <summary> 等待转向速度 度/s </summary>
        private float waitAngularSpeed;

        /// <summary> 当前旋转会耗时多久 </summary>
        private float turnTime;

        #endregion

        /// <summary>
        /// 当抵达路径点后触发事件（即使有等待时间一个路径点也只会触发一次）
        /// </summary>
        public Action onReachEvent;

        /// <summary> 是否已经广播过抵达事件 </summary>
        private bool hadBroadcastReachEvent;


        /// <summary>
        /// 判断角色靠近距离的平方
        /// </summary>
        private float sqlAvatarTriggerEventDistance;

        /// <summary>
        /// 延时启动的间隔时间
        /// </summary>
        private int delay;

        /// <summary>
        /// 延时到什么时间启动
        /// </summary>
        private float delayTillTime;

        public void SetPara(SceneGroup sceneGroup)
        {
            this.sceneGroup = sceneGroup;
        }
        protected override void InitInternal()
        {
            base.InitInternal();
            SetRoute(config.Route, config.Delay);
            Messager.Instance.AddListener(parent.Id, MessageId.ResumePlatformMove, Resume);
        }
        
        protected override void DisposeInternal()
        {
            Messager.Instance.RemoveListener(parent.Id, MessageId.ResumePlatformMove, Resume);
            Clear();
            base.DisposeInternal();
        }

        private void Clear()
        {
            this.sceneGroup = null;
            sqlAvatarTriggerEventDistance = 0;
            route = null;
            this.startTime = 0;
            this.startPos = Vector3.zero;
            this.beginTime = 0;
            this.needTime = 0;
            this.speed = 0;
            this.n = 0;
            this.driveByMoveComponent = false;
            this.turnTime = 0;
            this.moveAngularSpeed = 0;
            this.axis = default;
            this.backPoints = null;
            this.rotType = default;
            this.isBack = false;
            this.routeType = default;
            this.rotRoundLeaveDir = default;
            this.hadBroadcastReachEvent = false;
            this.hasAvatarNearEvent = false;
            this.onReachEvent = null;
            delayTillTime = 0;
            delay = 0;
            enable = false;
            IsStart = false;
            IsPause = false;
            arrived = false;
            arriveTime = 0;
            lastToTarget = Vector3.zero;
            EndDrive();
            ClearMoveComponentInput();
        }
        
        
        public void OnStart()
        {
            if (this.IsStart) return;
            IsStart = true;
            IsPause = false;
            onMoveStateChange?.Invoke(true);
            if (route == null)
            {
                Log.Error("未设置路由");
                return;
            }

            delayTillTime = 0;
            delay = 0;
            this.isBack = false;
            this.enable = true;
            this.n = -1;
        }

        protected override void UpdateInternal()
        {
            var nowtime = GameTimerManager.Instance.GetTimeNow() / 1000f;
            #region 延迟启动

            float delay = this.delay / 1000f;
            if (this.delay > 0 && delayTillTime <= 0)
            {
                delayTillTime = nowtime + delay;
            }

            if (nowtime < delayTillTime)
            {
                return;
            }

            if (this.beginTime > 0)
            {
                this.startTime += delay;
                this.beginTime += delay;
                this.updateTime += delay;
            }

            delayTillTime = 0;
            this.delay = 0;

            #endregion

            #region 开始时间

            if (this.beginTime <= 0 && enable)
            {
                this.beginTime = nowtime;
                this.updateTime = this.beginTime;
                this.startTime = this.beginTime;
                this.needTime = 0;
                this.waitTime = 0;
                this.SetNextTarget();
            }

            #endregion

            if (hasAvatarNearEvent)
            {
                var sceneGroupActor = parent.GetComponent<SceneGroupActorComponent>();
                if (sceneGroupActor != null && SceneManager.Instance.CurrentScene is MapScene scene)
                {
                    var avatar = scene.Self;
                    if (avatar != null &&
                        Vector3.SqrMagnitude(avatar.Position - parent.Position) <
                        sqlAvatarTriggerEventDistance)
                    {
                        Messager.Instance.Broadcast(sceneGroupActor.SceneGroup.Id,MessageId.SceneGroupEvent,new AvatarNearPlatformEvt
                        {
                            ActorId = sceneGroupActor.LocalId,
                            RouteId = route.LocalId,
                            PointIndex = this.NextTarget.Index, 
                            IsMoving = enable
                        });
                    }
                }
            }

            if (driveByMoveComponent)
            {
                OnUpdateWithMoveComponent(nowtime);
            }
            else if (!useAnimMove)
            {
                OnUpdateWithVelocity(nowtime);
            }
            else
            {
                OnUpdateWithAnim(nowtime);
            }
        }

        /// <summary>
        /// 使用速度移动
        /// </summary>
        /// <param name="nowtime"></param>
        private void OnUpdateWithVelocity(float nowtime)
        {
            Unit unit = parent as Unit;
            float lastUpdateTime = this.updateTime;
            float elapsetime = nowtime - lastUpdateTime;
            this.updateTime = nowtime;
            if (!this.enable) //暂停中
            {
                this.startTime += this.updateTime - lastUpdateTime;
                return;
            }

            float moveTime = this.updateTime - this.startTime;


            if (moveTime <= 0)
            {
                return;
            }

            // 计算位置插值
            if (moveTime >= this.needTime)
            {
                unit.Position = this.NextTarget.GetPosition(sceneGroup);
                if (this.waitAngularSpeed == 0)
                {
                    unit.Rotation = this.rotRoundLeaveDir;
                }
            }
            else
            {
                // 计算位置插值
                float amount = moveTime * 1f / this.needTime;
                if (amount > 0)
                {
                    Vector3 newPos = Vector3.Lerp(this.startPos, this.NextTarget.GetPosition(sceneGroup), amount);
                    unit.Position = newPos;
                }

                // 计算方向
                if (this.turnTime > 0)
                {
                    unit.Rotation = Quaternion.Euler(unit.Rotation.eulerAngles + this.axis * moveAngularSpeed * elapsetime);
                }
            }

            moveTime -= this.needTime;

            // 进入了配置的抵达范围
            if (Vector3.SqrMagnitude(unit.Position - this.NextTarget.GetPosition(sceneGroup)) <= sqlArriveRange)
            {
            }

            // 表示这个点还没走完，等下一帧再来
            if (moveTime < 0)
            {
                return;
            }

            // 到这里说明这个点已经走完
            if (hasReachEvent && !hadBroadcastReachEvent)
            {
                var sceneGroupActor = unit.GetComponent<SceneGroupActorComponent>();
                if (sceneGroupActor != null)
                {
                    Messager.Instance.BroadcastNextFrame(sceneGroupActor.SceneGroup.Id,MessageId.SceneGroupEvent,new PlatformReachPointEvt
                    {
                        ActorId = sceneGroupActor.LocalId,
                        RouteId = route.LocalId,
                        PointIndex = this.NextTarget.Index,
                    });
                }

                onReachEvent?.Invoke(); // todo:是到达目标点再广播，还是到达配置范围内就广播？
                hadBroadcastReachEvent = true;
            }

            if (moveTime < waitTime)
            {
                // 计算方向插值
                unit.Rotation = Quaternion.Euler(unit.Rotation.eulerAngles + this.axis * waitAngularSpeed * elapsetime);
                return;
            }

            if (reachStop) //到达停止,等待再唤醒
            {
                Pause();
                return;
            }

            // 如果是最后一个点
            if (this.n >= this.targets.Length - 1)
            {
                var pos = this.NextTarget.GetPosition(sceneGroup);
                if (this.targets.Length > 0)
                    unit.Position = pos;

                if (routeType == RouteType.OneWay)
                {
                    this.Clear();
                    return;
                }
                else
                {
                    this.n = 0; //终点作为起点
                    if (routeType == RouteType.Reciprocate)
                    {
                        isBack = !isBack;
                    }
                }
            }

            this.SetNextTarget();
        }

        /// <summary>
        /// 使用动画移动
        /// </summary>
        /// <param name="nowtime"></param>
        protected virtual void OnUpdateWithAnim(float nowtime)
        {
        }

        /// <summary>
        /// UseMoveComponent 通道：本策略只负责选点、下发方向、判定到达；
        /// 实际位移由实体自己的 MoveComponent 完成（Simple/Rigidbody 走 Direction×自身 Speed，
        /// Animator 走根运动 + FSM MotionFlag），PlatformMove 不再写 Position。
        /// </summary>
        private void OnUpdateWithMoveComponent(float nowtime)
        {
            Unit unit = parent as Unit;
            var input = moveComponent?.CharacterInput;
            if (unit == null || input == null) return;

            float lastUpdateTime = this.updateTime;
            this.updateTime = nowtime;
            if (!this.enable)
            {
                this.startTime += this.updateTime - lastUpdateTime;
                ClearMoveComponentInput();
                return;
            }

            // 硬控期间不继续下发移动意图：移动/动画通道各自还会在消费点拦一次，这里提前清一遍
            // 是为了让动画通道立刻把 MotionFlag 切回待机，避免"被眩晕但原地跑步"。
            var control = parent.GetComponent<ControlComponent>();
            if (control != null && !control.CanDo(ControlFlag.Move))
            {
                ClearMoveComponentInput();
                return;
            }

            if (driveRotateSpeed < 0f)
            {
                driveRotateSpeed = input.RotateSpeed;
            }
            // CalculateLookDirection 把 Direction.x/z 当局部输入，和 SimpleMove 把 Direction 当世界方向冲突；
            // 这里统一用世界方向下发，并关掉基类转向，由本策略直接写朝向（根运动通道按此朝向重定向）。
            input.RotateSpeed = 0f;
            // 固化路径在部署期已完成路塔互斥，运行期跳过 ORCA/墙/地形/角色互斥约束。
            // 否则镜像叠在同一起点时 ConstrainActor 会把位移几何投影到零（速度非零但 pos 不动）。
            moveComponent.SkipConstraint = true;

            Vector3 targetPos = this.NextTarget.GetPosition(sceneGroup);
            Vector3 to = targetPos - parent.Position;
            float arriveRangeSq = sqlArriveRange > 0f
                ? sqlArriveRange
                : MoveComponentArriveRange * MoveComponentArriveRange;

            if (!arrived)
            {
                bool crossed = lastToTarget.sqrMagnitude > 1e-8f && Vector3.Dot(lastToTarget, to) <= 0f;
                if (to.sqrMagnitude > arriveRangeSq && !crossed)
                {
                    Vector3 dir = to;
                    dir.y = 0f;
                    if (dir.sqrMagnitude > 1e-8f)
                    {
                        dir.Normalize();
                        if (control == null || control.CanDo(ControlFlag.Turn))
                        {
                            unit.Rotation = Quaternion.LookRotation(dir, Vector3.up);
                        }
                        input.MotionDirection = MotionDirection.Forward;
                        input.Direction = dir;
                        input.FaceDirection = dir;
                        // Simple/Rigidbody 的位移速度取自自身 NumericType.Speed，倍率保持 1；
                        // Animator 的根运动速度按 AI 的统一口径用 Speed 作为播放/速度倍率。
                        input.SpeedScale = useAnimMove ? GetNumericSpeed(unit) : 1f;
                        var fsm = parent.GetComponent<FsmComponent>();
                        if (fsm != null)
                        {
                            int flag = NextTarget.SpeedLevel > 0 ? NextTarget.SpeedLevel : (int)MotionFlag.Run;
                            fsm.SetData(FSMConst.MotionFlag, flag);
                            fsm.SetData(FSMConst.MotionDirection, (int)MotionDirection.Forward);
                        }
                    }
                    lastToTarget = to;
                    return;
                }

                arrived = true;
                arriveTime = nowtime;
                BroadcastPointReach(unit);
            }

            // 抵达后停止下发移动意图；动画通道必须同时清 MotionFlag，否则会原地踏步
            ClearMoveComponentInput();
            if (nowtime - arriveTime < waitTime) return;
            if (reachStop)
            {
                Pause();
                return;
            }

            if (this.n >= this.targets.Length - 1)
            {
                if (this.targets.Length > 0) unit.Position = targetPos;
                if (routeType == RouteType.OneWay)
                {
                    this.Clear();
                    return;
                }
                this.n = 0; //终点作为起点
                if (routeType == RouteType.Reciprocate)
                {
                    isBack = !isBack;
                }
            }

            this.SetNextTarget();
        }

        /// <summary>读取实体自身移速；Animator 通道按 AI 口径作为动画速度倍率，未配时退化 1。</summary>
        private static float GetNumericSpeed(Unit unit)
        {
            var nc = unit.GetComponent<NumericComponent>();
            float speed = nc != null ? nc.GetAsFloat(NumericType.Speed) : 0f;
            return speed > 0f ? speed : 1f;
        }

        /// <summary>到达事件与旧通道共用同一口径：一个点只广播一次。</summary>
        private void BroadcastPointReach(Unit unit)
        {
            if (!hasReachEvent || hadBroadcastReachEvent) return;
            var sceneGroupActor = unit.GetComponent<SceneGroupActorComponent>();
            if (sceneGroupActor != null)
            {
                Messager.Instance.BroadcastNextFrame(sceneGroupActor.SceneGroup.Id, MessageId.SceneGroupEvent, new PlatformReachPointEvt
                {
                    ActorId = sceneGroupActor.LocalId,
                    RouteId = route.LocalId,
                    PointIndex = NextTarget.Index,
                });
            }
            onReachEvent?.Invoke();
            hadBroadcastReachEvent = true;
        }

        /// <summary>清掉下发给实体 MoveComponent 的移动意图；动画通道同时切回待机。</summary>
        private void ClearMoveComponentInput()
        {
            if (moveComponent != null) moveComponent.SkipConstraint = false;
            var input = moveComponent?.CharacterInput;
            if (input != null)
            {
                input.Direction = Vector3.zero;
                input.FaceDirection = Vector3.zero;
                input.MotionDirection = MotionDirection.Idle;
            }
            var fsm = parent?.GetComponent<FsmComponent>();
            if (fsm != null && fsm.KeyExist(FSMConst.MotionFlag))
            {
                fsm.SetData(FSMConst.MotionFlag, (int)MotionFlag.Idle);
                fsm.SetData(FSMConst.MotionDirection, (int)MotionDirection.Idle);
            }
        }

        /// <summary>退出 MoveComponent 通道时归还 CharacterInput.RotateSpeed。</summary>
        private void EndDrive()
        {
            if (moveComponent != null) moveComponent.SkipConstraint = false;
            if (driveRotateSpeed < 0f) return;
            var input = moveComponent?.CharacterInput;
            if (input != null) input.RotateSpeed = driveRotateSpeed;
            driveRotateSpeed = -1f;
        }

        /// <summary>
        /// 设置下一个路径点
        /// </summary>
        private void SetNextTarget()
        {
            var unit = parent as Unit;
            ++this.n;

            hadBroadcastReachEvent = false;
            bool wasDrive = driveByMoveComponent;
            driveByMoveComponent = NextTarget.UseMoveComponent;
            arrived = false;
            arriveTime = 0f;
            lastToTarget = Vector3.zero;
            if (!driveByMoveComponent)
            {
                EndDrive();
                ClearMoveComponentInput();
            }
            //移动速度（MoveComponent 通道忽略，速度取自实体自身）
            this.speed = NextTarget.TargetVelocity;

            //指向目标点的向量
            Vector3 faceV = this.GetFaceV();
            float distance = faceV.magnitude;

            // 插值的起始点要以unit的真实位置来算
            this.startPos = unit.Position;

            //更新起始时间
            this.startTime += this.needTime + this.waitTime;
            //更新需要移动的时间
            this.needTime = driveByMoveComponent ? 0f : distance / this.speed;
            // 从 MoveComponent 切回旧通道时，以当前时刻/位置重新起算，避免用旧 needTime 直接跳到终点
            if (wasDrive && !driveByMoveComponent)
            {
                this.startTime = GameTimerManager.Instance.GetTimeNow() / 1000f;
                this.updateTime = this.startTime;
            }
            // 到达后等待时间
            this.waitTime = NextTarget.WaitTime;
            // 达到后等待
            this.reachStop = NextTarget.ReachStop;
            // 达到后广播
            this.hasReachEvent = NextTarget.HasReachEvent;
            // 角色靠近广播
            this.hasAvatarNearEvent = reachStop || NextTarget.HasAvatarNearEvent;

            // MoveComponent 通道的朝向由 OnUpdateWithMoveComponent 每帧按世界方向下发
            if (driveByMoveComponent) return;

            if (rotType == RotType.ROT_AUTO || (n == 0 && rotType != RotType.ROT_NONE))
            {
                var to = Quaternion.LookRotation(faceV, Vector3.up);
                unit.Rotation = to;
            }

            //持续旋转 todo:
            if (rotType == RotType.ROT_ANGLE)
            {
                this.moveAngularSpeed = NextTarget.RotAngleMoveSpeed;
                this.waitAngularSpeed = NextTarget.RotAngleWaitSpeed;
                // 要用transform的位置
                if (faceV.sqrMagnitude < 0.0001f)
                {
                    return;
                }

                if (NextTarget.RotAngleSameStop)
                {
                    float angle = 360f;
                    this.turnTime = moveAngularSpeed > 0 ? angle / speed : 0;
                }
                else
                {
                    this.turnTime = needTime;
                }

                this.rotRoundReachDir = unit.Rotation;
                this.rotRoundLeaveDir = unit.Rotation;
                return;
            }

            //旋转指定圈数
            if (rotType == RotType.ROT_ROUND)
            {
                this.turnTime = needTime;

                // 要用transform的位置
                if (faceV.sqrMagnitude < 0.0001f)
                {
                    return;
                }

                var nextRotRoundReachDir = NextTarget.GetRotRoundReachDir(sceneGroup);
                var nextRotRoundLeaveDir = NextTarget.GetRotRoundLeaveDir(sceneGroup);
                this.rotRoundReachDir = Quaternion.Euler(nextRotRoundReachDir);
                this.rotRoundLeaveDir = Quaternion.Euler(nextRotRoundLeaveDir);
                var angle = GetAngle(unit.Rotation.eulerAngles, nextRotRoundReachDir);
                this.moveAngularSpeed =
                    n == 0 ? 0 : (angle + NextTarget.RotRoundReachRounds * 360) / turnTime; //第一个点不需要转弯
                if (NextTarget.WaitTime == 0)
                {
                    this.waitAngularSpeed = 0;
                }
                else
                {
                    if (n == 0) //第一个点等到了目标点再转弯
                    {
                        angle = GetAngle(unit.Rotation.eulerAngles, nextRotRoundLeaveDir);
                    }
                    else
                    {
                        angle = GetAngle(nextRotRoundReachDir, nextRotRoundLeaveDir);
                    }

                    this.waitAngularSpeed = (angle + NextTarget.RotRoundWaitRounds * 360) / waitTime;
                }

                return;
            }

            if (rotType == RotType.ROT_AUTO)
            {
                this.turnTime = needTime;

                // 要用transform的位置
                if (faceV.sqrMagnitude < 0.0001f)
                {
                    return;
                }

                this.rotRoundReachDir = unit.Rotation;
                this.rotRoundLeaveDir = this.rotRoundReachDir;
                this.moveAngularSpeed = 0; //移动不需要转弯
                if (NextTarget.WaitTime == 0)
                {
                    this.waitAngularSpeed = 0;
                }
                else
                {
                    var next = GetPointAfterNextTarget();
                    var nextFaceV = next.GetPosition(sceneGroup) - NextTarget.GetPosition(sceneGroup);
                    var to = Quaternion.LookRotation(nextFaceV, Vector3.up);
                    var angle = GetAngle(unit.Rotation.eulerAngles, to.eulerAngles);
                    this.waitAngularSpeed = angle / waitTime;
                }

                return;
            }

            //无转向
            this.moveAngularSpeed = 0;
            this.waitAngularSpeed = 0;
            if (Mathf.Abs(faceV.x) > 0.01 || Mathf.Abs(faceV.z) > 0.01)
            {
                this.rotRoundReachDir = unit.Rotation;
                this.rotRoundLeaveDir = unit.Rotation;
            }

            this.turnTime = 0;
        }

        /// <summary>
        /// 计算夹角
        /// </summary>
        /// <param name="from"></param>
        /// <param name="to"></param>
        /// <returns></returns>
        private float GetAngle(Vector3 from, Vector3 to)
        {
            float res = 0;
            if (route.RotAngleType == RotAngleType.ROT_ANGLE_X)
            {
                res = to.x - from.x;
            }
            else if (route.RotAngleType == RotAngleType.ROT_ANGLE_Y)
            {
                res = to.y - from.y;
            }
            else
            {
                res = to.z - from.z;
            }

            while (res < -180)
            {
                res += 360;
            }

            while (res > 180)
            {
                res -= 360;
            }

            return res;
        }

        /// <summary>
        /// 获取指向目标的方向向量
        /// </summary>
        /// <returns></returns>
        private Vector3 GetFaceV()
        {
            return this.NextTarget.GetPosition(sceneGroup) - parent.Position;
        }

        /// <summary>
        /// 获取NextTarget的下一个点
        /// </summary>
        /// <returns></returns>
        private ConfigWaypoint GetPointAfterNextTarget()
        {
            if (n == targets.Length - 1)
            {
                if (routeType == RouteType.Reciprocate) //终点作为起点
                {
                    return targets[n - 1];
                }
                else if (routeType == RouteType.Loop) //终点作为起点
                {
                    return targets[1];
                }
                else if (routeType == RouteType.OneWay)
                {
                }

                return targets[n];
            }

            return targets[n + 1];
        }

        protected void OnStop()
        {
            IsStart = false;
            IsPause = false;
            onMoveStateChange?.Invoke(false);
            this.beginTime = 0;
            enable = false;
            this.needTime = 0;
            this.waitTime = 0;
            route = null;
            arrived = false;
            arriveTime = 0f;
            lastToTarget = Vector3.zero;
            driveByMoveComponent = false;
            EndDrive();
            ClearMoveComponentInput();
        }

        public void Pause()
        {
            if (!IsPause)
            {
                IsPause = true;
                onMoveStateChange?.Invoke(false);
            }
            enable = false;
            ClearMoveComponentInput();
        }

        /// <summary>
        /// 停止后重新唤醒
        /// </summary>
        public void Resume()
        {
            if (this.IsPause) //广播过事件后被重新唤醒
            {
                reachStop = false;
                IsPause = false;
                onMoveStateChange?.Invoke(true);
            }
            enable = true;
        }

        public void Stop()
        {
            SetRoute(null);
        }

        /// <summary>
        /// 设置路径
        /// </summary>
        /// <param name="route"></param>
        /// <param name="startDelay">延时启动</param>
        public void SetRoute(ConfigRoute route, int startDelay = -1)
        {
            if (this.route != null)
            {
                OnStop();
            }

            this.route = route;
            if (route != null)
            {
                rotType = this.route.RotType;
                routeType = this.route.Type;
                //来回路径的返回路径点
                if (routeType == RouteType.Reciprocate)
                {
                    backPoints = new ConfigWaypoint[this.route.Points.Length];
                    for (int i = 0; i < this.route.Points.Length; i++)
                    {
                        backPoints[this.route.Points.Length - 1 - i] = this.route.Points[i];
                    }
                }

                sqlArriveRange = this.route.ArriveRange * this.route.ArriveRange;
                sqlAvatarTriggerEventDistance = this.route.AvatarNearRange * this.route.AvatarNearRange;
                if (this.route.RotAngleType == RotAngleType.ROT_ANGLE_X)
                {
                    axis = Vector3.forward;
                }
                else if (this.route.RotAngleType == RotAngleType.ROT_ANGLE_Y)
                {
                    axis = Vector3.up;
                }
                else
                {
                    axis = Vector3.left;
                }

                if (startDelay >= 0)
                {
                    DelayStart(startDelay);
                }
            }
        }

        /// <summary>
        /// 延时启动
        /// </summary>
        /// <param name="delay"></param>
        public void DelayStart(int delay)
        {
            if (delay < 0) return;
            OnStart();
            if (delay > 0)
            {
                this.delay = delay;
            }
        }
        /// <summary>
        /// 延时启动
        /// </summary>
        /// <param name="delay"></param>
        public void DelayResume(int delay)
        {
            Resume();
            if (delay > 0)
            {
                this.delay = delay;
            }
        }
    }
}