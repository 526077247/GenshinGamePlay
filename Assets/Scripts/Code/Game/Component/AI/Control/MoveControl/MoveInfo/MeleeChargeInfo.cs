using UnityEngine;

namespace TaoTie
{
    public class MeleeChargeInfo: MoveInfoBase
    {
        public const int RETRY_TIMES = 3; 
        public enum ChargeStatus
        {
            Inactive = 0,
            Charging = 1
        }
        
        public ChargeStatus Status; 
        public Vector3 CurDestination;
        // private int retryTimes;
        public static MeleeChargeInfo Create()
        {
            return ObjectPool.Instance.Fetch<MeleeChargeInfo>();
        }
        public override void Enter(AILocomotionHandler taskHandler, AIKnowledge aiKnowledge, AIManager aiManager)
        {
            if (Status == ChargeStatus.Inactive)
            {
                StartCharge(taskHandler, aiKnowledge);
            }
        }

        /// <summary>
        /// 发起/重启近战冲锋。目标切换或 follow 任务自然结束后，Enter 不一定会再被调用
        /// （decision.Move 不变时 MoveDecisionChanged 不置位），必须由 UpdateInternal 自恢复。
        /// </summary>
        private void StartCharge(AILocomotionHandler taskHandler, AIKnowledge aiKnowledge)
        {
            if (aiKnowledge.MeleeChargeTactic?.Data == null)
            {
                taskHandler.UpdateMotionFlag(MotionFlag.Idle);
                return;
            }
            if (aiKnowledge.TargetKnowledge.TargetEntity == null)
            {
                Status = ChargeStatus.Inactive;
                return;
            }
            ConfigAIMeleeChargeData data = aiKnowledge.MeleeChargeTactic.Data;

            float stopDistance = data.StopDistance;
            bool useMeleeSlot = data.UseMeleeSlot;
            float turnSpeed = data.TurnSpeedOverride;

            MotionFlag speedLevel = data.SpeedLevel;

            AILocomotionHandler.ParamFollowMove param = new AILocomotionHandler.ParamFollowMove
            {
                Anchor = aiKnowledge.TargetKnowledge.TargetEntity,
                UseMeleeSlot = useMeleeSlot,
                SpeedLevel = speedLevel,
                TurnSpeed = turnSpeed,
                StopDistance = stopDistance
            };

            taskHandler.CreateFollowMoveTask(param);
            Status = ChargeStatus.Charging;
        }

        public override void UpdateInternal(AILocomotionHandler taskHandler, AIKnowledge aiKnowledge, AIComponent lcai,
            AIManager aiManager)
        {
            if (aiKnowledge.MeleeChargeTactic?.Data == null) return;
            if (aiKnowledge.TargetKnowledge.TargetEntity == null) return;
            ConfigAIMeleeChargeData data = aiKnowledge.MeleeChargeTactic.Data;
            float stopDistance = data.StopDistance;
            float distance = Vector3.Distance(aiKnowledge.CurrentPos,
                aiKnowledge.TargetKnowledge.TargetEntity.Position);

            // 自恢复：需要继续接近，但 follow 任务已经停了（目标切换/到位后 Finished）。
            // 此时 Status 可能仍停在 Charging，而决策不变 → Enter 永不再来 → 永久站桩。
            if (distance >= stopDistance && taskHandler.CurrentState != LocoTaskState.Running)
            {
                StartCharge(taskHandler, aiKnowledge);
                return;
            }

            if (Status == ChargeStatus.Charging)
            {
                if (distance < data.InnerDistance && taskHandler.CurrentState == LocoTaskState.Running)
                {
                    taskHandler.UpdateTaskSpeed(data.SpeedLevelInner);
                }
                if (distance < stopDistance)
                {
                    Status = ChargeStatus.Inactive;
                }
            }
        }
        
        public override void UpdateLoco(AILocomotionHandler handler, AITransform currentTransform, ref LocoTaskState state)
        {
            
        }

        public override void Leave(AILocomotionHandler taskHandler, AIKnowledge aiKnowledge, AIManager aiManager)
        {
            base.Leave(taskHandler, aiKnowledge, aiManager);
            Status = ChargeStatus.Inactive;
        }

        public override void Dispose()
        {
            Status = ChargeStatus.Inactive;
            // retryTimes = 0;
            ObjectPool.Instance.Recycle(this);
        }
    }
}