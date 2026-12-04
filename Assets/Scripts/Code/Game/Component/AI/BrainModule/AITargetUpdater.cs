using UnityEngine;

namespace TaoTie
{
    /// <summary>
    /// 目标
    /// </summary>
    public class AITargetUpdater: BrainModuleBase
    {
        private AIComponent aiComponent;
        private PathQueryTask targetPathQuery;
        private long nextQueryTime;
        /// <summary>
        /// 上一次寻路目的点
        /// </summary>
        private Vector3 lastQueryTarget;
        /// <summary>
        /// 上一次处理的目标ID
        /// </summary>
        private long lastTargetID;

        /// <summary>
        /// 当前目标寻路任务
        /// </summary>
        public PathQueryTask TargetPathQuery => targetPathQuery;
        protected override void InitInternal()
        {
            base.InitInternal();
            aiComponent = knowledge.Entity.GetComponent<AIComponent>();
        }


        protected override void UpdateMainThreadInternal()
        {
            Collect(knowledge.TargetKnowledge);
            Process(knowledge.TargetKnowledge);
        }

        private void Collect(AITargetKnowledge tk)
        {
            var mainThreat = knowledge.ThreatKnowledge.MainThreat;

            if (mainThreat != null)
            {
                if (tk.TargetEntity == null || tk.TargetEntity.Id != mainThreat.Id)
                {
                    tk.SetEntityTarget(AITargetSource.Threat, mainThreat.Id, aiComponent);
                    // SetEntityTargetInternal 会把 TargetLKP 清空。新目标此刻若已不在 EnemySensibles
                    // （转身/视锥外、被遮挡），Process 就没有任何地方回填 LKP：
                    // IsCombatFixedMoveValid 因 TargetLKP==null 为假 → 决策树落 Move:0；
                    // CombatFixedMoveInfo.StartMove 也直接 Idle。ThreatPos 本身就是该目标上一次被
                    // 感知到的位置，拿它做初始 LKP 只是把威胁记忆里的最后位置交回追踪模块，
                    // 随后被 Process 的正常感知刷新覆盖。
                    if (tk.TargetLKP == null && mainThreat.ThreatPos != Vector3.zero)
                        tk.TargetLKP = mainThreat.ThreatPos;
                }

                if (tk.TargetEntity != null && tk.TargetEntity.GetComponent<CombatComponent>() == null)
                {
                    mainThreat.DecreaseThreat(ThreatInfo.THREATVAL_MAX);
                }

                if (knowledge.ThreatKnowledge.Config.ClearThreatByLostPath)
                {
                    var timeNow = GameTimerManager.Instance.GetTimeNow();
                    // 寻路失败累计到一定时间才放弃该目标，交给 SelectTarget 按「距离×威胁度」重选；
                    // 启动与检查必须是同一个计时器（原代码启动 LctByEntityDisappear 却检查
                    // LctByFarDistance，后者由超距逻辑掌控，导致丢路径永远不触发重选）。
                    if (tk.HasPath == AITargetHasPathType.Failed)
                    {
                        if (!mainThreat.LctByEntityDisappear.IsRunning())
                            mainThreat.LctByEntityDisappear.Start(timeNow);
                    }
                    else
                    {
                        // 寻路恢复就清零累计，避免误清仍可达的目标。
                        mainThreat.LctByEntityDisappear.Reset(timeNow);
                        mainThreat.LctByEntityDisappear.Stop();
                    }
                    if (mainThreat.LctByEntityDisappear.IsElapsed(timeNow, knowledge.ThreatKnowledge.Config.ClearThreatTimerByLostPath))
                    {
                        mainThreat.DecreaseThreat(ThreatInfo.THREATVAL_MAX);
                    }
                }

                // 必须每帧重申，而不是只在目标切换时写一次：
                // CombatComponent 的 attackTarget 会被死亡回收 / 显式 SetAttackTarget(0) / 选中权变化清掉，
                // 清掉后目标 Id 没变，旧逻辑再也不会把目标写回去，表现就是「AI 追着目标但不打」。
                aiComponent.SetCombatAttackTarget(mainThreat.Id);
            }
            else
            {
                bool hadEntityTarget = tk.TargetType == AITargetType.EntityTarget;
                tk.ClearTarget(AITargetType.EntityTarget);
                // 目标丢失也要通知战斗层，否则 CombatComponent 会一直抱着上一个目标不放。
                if (hadEntityTarget)
                    aiComponent.SetCombatAttackTarget(0);
            }
        }

        private void Process(AITargetKnowledge tk)
        {
            tk.HasLineOfSight = false;
            tk.HasPath = AITargetHasPathType.Invalid;
            if (tk.TargetType== AITargetType.EntityTarget&&tk.TargetEntity == null)
                return;
            if (tk.TargetType== AITargetType.InvalidTarget)
                return;
            
            if (tk.TargetType!= AITargetType.InvalidTarget && tk.TargetID != lastTargetID)
            {
                lastTargetID = tk.TargetID;
                lastQueryTarget = Vector3.zero;
                nextQueryTime = 0;
            }
            var pos = knowledge.Entity.Position;
            Vector3 targetPos = tk.TargetPosition;
            if (tk.TargetType == AITargetType.EntityTarget)
            {
                targetPos = tk.TargetEntity.Position;
            }

            //能否看见
            if (knowledge.SensingKnowledge.EnemySensibles?.TryGetValue(tk.TargetID, out var sensible) == true)
            {
                tk.HasLineOfSight = sensible.HasLineOfSight;
                // 只要在感知列表内（视觉 LOS 或 Feel 近身感知）就刷新最后感知位置。
                // 旧逻辑只在视觉 LOS 为真时刷新：矮小静态目标贴身后 LOS 会高频抖动，
                // LKP 不刷新 -> pathTarget 为空 -> 寻路任务被 dispose -> 决策树落到 Move=0 站桩。
                // LOS 仍只供冲锋/面向移动条件使用。
                tk.TargetLKP = targetPos;
            }
            //统一以最后感知位置(LKP)作为寻路/移动目的地；没有LKP即感知不到目标位置，不进行追踪
            var pathTarget = tk.TargetLKP;

            tk.TargetDistance = (pos - targetPos).magnitude;
            tk.TargetDistanceY = pos.y - targetPos.y;

            var posXZ = pos;
            posXZ.y = 0;
            var targetPosXZ = targetPos;
            targetPosXZ.y = 0;
            tk.TargetDistanceXZ = (posXZ - targetPosXZ).magnitude;

            // 水平方向向量：targetPosXZ.y 已置 0，自身位置也必须投影到同一水平面。
            // 否则 dir.y = -CurrentPos.y（站在高台上就是很大的负值），dir 几乎纯竖直，
            // SignedAngle 算出的 yaw/pitch 超过技能 CastCondition 的角度上限，贴脸目标反被过滤。
            var selfPosXZ = knowledge.CurrentPos;
            selfPosXZ.y = 0;
            var dir = targetPosXZ - selfPosXZ;
            if (pathTarget != null)
            {
                var pathPos = pathTarget.Value;
                var delta = pathPos - lastQueryTarget;
                var movedXZ = delta.x * delta.x + delta.z * delta.z > 1f;
                var movedY = Mathf.Abs(delta.y) > 2f;
                if (lastQueryTarget != pathPos && (GameTimerManager.Instance.GetTimeNow() > nextQueryTime ||
                    movedXZ || movedY))
                {
                    nextQueryTime += 1000;
                    targetPathQuery?.Dispose();
                    targetPathQuery = knowledge.PathFindingKnowledge.CreatePathQueryTask(knowledge.CurrentPos, pathPos);
                    lastQueryTarget = pathPos;
                }
            }
            else
            {
                //感知不到：无可追踪位置，丢弃已有寻路结果
                targetPathQuery?.Dispose();
                targetPathQuery = null;
                lastQueryTarget = Vector3.zero;
            }
            tk.TargetPosition = targetPos;
            tk.TargetRelativeAngleYaw = Vector3.SignedAngle(knowledge.Entity.Forward, dir, Vector3.up);
            tk.TargetRelativeAngleYawAbs = Mathf.Abs(tk.TargetRelativeAngleYaw);
            tk.TargetRelativeAnglePitch = Vector3.SignedAngle(knowledge.Entity.Forward, dir, Vector3.right);
            tk.TargetRelativeAnglePitchAbs = Mathf.Abs(tk.TargetRelativeAnglePitch);
            //是否在防御范围内
            tk.TargetInDefendArea = knowledge.DefendAreaKnowledge.CheckInDefendArea(targetPos);
            
            var skillAnchorPosition = knowledge.TargetKnowledge.SkillAnchorPosition;
            skillAnchorPosition.y = 0;
            tk.SkillAnchorDistance = Vector3.Distance(posXZ, skillAnchorPosition);
            
            if (targetPathQuery != null)
            {
                if (targetPathQuery.Status == QueryStatus.Success)
                {
                    //直线寻路：仅当自身与寻路目的地之间无障碍时才算可寻路
                    if ((targetPathQuery.Type == NavMeshUseType.NotUse ||
                         (targetPathQuery.Type == NavMeshUseType.Auto &&
                          knowledge.PathFindingKnowledge.Type == PathFindingType.Link)) &&
                        PhysicsHelper.LinecastScene(knowledge.CurrentPos, targetPathQuery.Destination, out _))
                    {
                        tk.HasPath = AITargetHasPathType.Failed;
                    }
                    else
                    {
                        tk.HasPath = AITargetHasPathType.Success;
                    }
                }
                else if (targetPathQuery.Status == QueryStatus.Fail)
                {
                    tk.HasPath = AITargetHasPathType.Failed;
                }
            }
        }

        protected override void ClearInternal()
        {
            base.ClearInternal();
            targetPathQuery?.Dispose();
            targetPathQuery = null;
            nextQueryTime = 0;
            lastQueryTarget = Vector3.zero;
            lastTargetID = 0;
            aiComponent = null;
        }
    }
}