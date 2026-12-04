using System;
using System.Collections.Generic;
using UnityEngine;

namespace TaoTie
{
    /// <summary>
    /// AI组件，注意回收的问题
    /// </summary>
    public class AIComponent: Component,IComponent<ConfigAIBeta>,IComponent<ConfigAIBeta, ConfigShape>
    {

        protected AIManager aiManager;
        
        public bool Enabled = true;
        /// <summary> 收集的信息 </summary>
        protected AIKnowledge knowledge;

        /// <summary> 这一帧决策结果 </summary>
        protected AIDecision decision = new AIDecision();
        /// <summary> 上一帧决策结果 </summary>
        protected AIDecision decisionOld = new AIDecision();
        /// <summary> 移动</summary>
        protected AIMoveUpdater MoveUpdater = new AIMoveUpdater();
        /// <summary> 寻路 </summary>
        protected AIPathfindingUpdater Pathfinder = new AIPathfindingUpdater();
        /// <summary> 目标 </summary>
        protected AITargetUpdater TargetUpdater = new AITargetUpdater();
        /// <summary> 感知 </summary>
        protected AISensingUpdater SensingUpdater = new AISensingUpdater();
        /// <summary> 威胁 </summary>
        protected AIThreatUpdater ThreatUpdater = new AIThreatUpdater();
        /// <summary> pose </summary>
        protected AIPoseControlUpdater PoseControlUpdater = new AIPoseControlUpdater();
        /// <summary> 技能 </summary>
        protected AISkillUpdater SkillUpdater = new AISkillUpdater();

        /// <summary> 行动执行器 </summary>
        protected AIActionControl ActionController = new AIActionControl();
        /// <summary> 移动执行器 </summary>
        protected AIMoveControl MoveController = new AIMoveControl();


        #region Event

        public Action<long, long> OnThreatTargetChanged;
        public Action<ThreatLevel, ThreatLevel> OnThreatLevelChanged;
        public Action<long> OnSetCombatAttackTarget;
        #endregion
        #region IComponent

        public void Init(ConfigAIBeta config)
        {
            Init(config, null);
        }

        public virtual void Init(ConfigAIBeta config, ConfigShape defendArea)
        {
            Enabled = true;
            parent.AddComponent<AIInputController>();
            if (SceneManager.Instance.CurrentScene is SceneManagerProvider scene)
            {
                aiManager = scene.GetManager<AIManager>();
            }
            knowledge = ObjectPool.Instance.Fetch<AIKnowledge>();
            knowledge.Init(GetParent<Actor>(), config, aiManager, defendArea);
            
            SensingUpdater.Init(knowledge);
            ThreatUpdater.Init(knowledge);
            TargetUpdater.Init(knowledge);
            Pathfinder.Init(knowledge);
            MoveUpdater.Init(knowledge);
            PoseControlUpdater.Init(knowledge);
            SkillUpdater.Init(knowledge);

            ActionController.Init(knowledge);
            MoveController.Init(knowledge);
            aiManager?.AddAI(this);
        }

        public virtual void Destroy()
        {
            aiManager?.RemoveAI(this);
            
            SensingUpdater.Clear();
            ThreatUpdater.Clear();
            TargetUpdater.Clear();
            Pathfinder.Clear();
            PoseControlUpdater.Clear();
            SkillUpdater.Clear();
            MoveUpdater.Clear();
            
            knowledge.Dispose();
            knowledge = null;
            aiManager = null;

            decision.Act = default;
            decision.Move = default;
            decision.Tactic = default;
            decisionOld.Act = default;
            decisionOld.Move = default;
            decisionOld.Tactic = default;
        }

        public virtual void Update()
        {
            if (!Enabled) return;
            //更新知识
            UpdateKnowledge();
            
            //决策
            UpdateDecision();
            
            //执行
            UpdateAction();
        }

        #endregion

        /// <summary>
        /// 主线程更新知识
        /// </summary>
        private void UpdateKnowledge()
        {
            SensingUpdater.UpdateMainThread();
            ThreatUpdater.UpdateMainThread();
            TargetUpdater.UpdateMainThread();
            Pathfinder.UpdateMainThread();
            MoveUpdater.UpdateMainThread();
            
            PoseControlUpdater.UpdateMainThread();
            SkillUpdater.UpdateMainThread();
        }

        /// <summary>
        /// 决策
        /// </summary>
        private void UpdateDecision()
        {
            knowledge.TacticChanged = false;
            decisionOld.Act = decision.Act;
            decisionOld.Tactic = decision.Tactic;
            decisionOld.Move = decision.Move;
            AIDecisionTree.Think(knowledge,decision);
            if (decision.Tactic != decisionOld.Tactic)
            {
                knowledge.TacticChanged = true;
            }
            if (decision.Move != decisionOld.Move)
            {
                knowledge.MoveDecisionChanged = true;
            }
#if UNITY_EDITOR
            var transform = parent.GetComponent<UnitModelComponent>()?.EntityView;
            if (transform != null)
            {
                var aiDebug = transform.GetComponent<AIDebug>();
                if (aiDebug != null && aiDebug.enabled)
                {
                    aiDebug.Act = decision.Act.ToString();
                    aiDebug.Tactic = decision.Tactic.ToString();
                    aiDebug.Move = decision.Move.ToString();
                    aiDebug.Target = knowledge.TargetKnowledge?.TargetEntity?.Id.ToString();
                    if (knowledge.TargetKnowledge?.TargetEntity != null)
                    {
                        aiDebug.TargetPos = knowledge.TargetKnowledge.TargetEntity.Position;
                        aiDebug.EyePos = knowledge.EyePos;
                        var actor = knowledge.TargetKnowledge.TargetEntity as Actor;
                        var height = actor?.ConfigActor?.Common?.ModelHeight ?? 0f;
                        aiDebug.TargetTopPos = height > 0f
                            ? aiDebug.TargetPos.Value + Vector3.up * height
                            : null;
                        aiDebug.HasLineOfSight = knowledge.TargetKnowledge.HasLineOfSight;
                        var pathQuery = TargetUpdater.TargetPathQuery;
                        aiDebug.PathPoints = pathQuery != null && pathQuery.Status == QueryStatus.Success ? pathQuery.Corners : null;
                    }
                    else
                    {
                        aiDebug.TargetPos = null;
                        aiDebug.EyePos = null;
                        aiDebug.TargetTopPos = null;
                        aiDebug.HasLineOfSight = false;
                        aiDebug.PathPoints = null;
                    }

                    aiDebug.ViewRange = knowledge.SensingKnowledge.ViewRange;
                    aiDebug.Alertness = knowledge.ThreatLevel.ToString();
                    aiDebug.SkillStatus = knowledge.ActionControlState.Status.ToString();
                }
            }
#endif
        }

        /// <summary>
        /// 执行决策结果
        /// </summary>
        private void UpdateAction()
        {
            ActionController.ExecuteAction(decision);
            MoveController.ExecuteMove(decision);
        }


        #region Public

        /// <summary>
        /// 把 AI 决策目标写入战斗锁定；0 表示目标丢失，清掉旧锁定。
        /// 目标需敌对且可被选中才写，否则清 0，避免锁到死亡/不可选中的实体上。
        /// </summary>
        public void SetCombatAttackTarget(long targetRuntimeID)
        {
            var combat = knowledge?.CombatComponent;
            if (combat == null) return;
            if (targetRuntimeID <= 0)
            {
                combat.SetAttackTarget(0L, null);
                return;
            }
            var self = GetParent<Unit>();
            var target = self != null && self.Parent != null ? self.Parent.Get(targetRuntimeID) : null;
            if (target != null && !target.IsDispose && AttackHelper.CheckIsEnemy(self, target)
                && TargetHelper.CanBeSelected(target))
                combat.SetAttackTarget(targetRuntimeID, null);
            else
                combat.SetAttackTarget(0L, null);
        }
        public long GetCombatAttackTarget()
        {
            if (knowledge.TargetKnowledge?.TargetEntity != null)
            {
                return knowledge.TargetKnowledge.TargetEntity.Id;
            }
            return 0;
        }
        
        public AIDecision GetDecision() => decision;
        public AIDecision GetDecisionOld() => decisionOld;

        public AISkillKnowledge GetSkillKnowledge() => knowledge.SkillKnowledge;

        #endregion
    }
}