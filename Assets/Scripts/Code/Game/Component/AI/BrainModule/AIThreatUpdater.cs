using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TaoTie
{
    /// <summary>
    /// 威胁模块
    /// </summary>
    public class AIThreatUpdater: BrainModuleBase
    {
        private AIComponent aiComponent;

        //警戒列表
        private readonly Dictionary<long, ThreatInfo> candidateList = new Dictionary<long, ThreatInfo>();
        //威胁列表
        private readonly Dictionary<long, ThreatInfo> threatList = new Dictionary<long, ThreatInfo>();

        private ThreatInfo topThreat = null;
        //current Target
        private ThreatInfo mainTarget = null;

        //强制离开战斗
        private bool forceLeaveCombat = false;

        /// <summary>
        /// 距离权重下限/上限：贴脸目标最多放大 2 倍。
        /// 下限必须足够小——FeelRange 只有 1m，若下限取 0.35，距离超过 1/0.35≈2.86m 后
        /// 所有目标权重全部封底，中间区域（3~6m）的目标在评分上无法区分远近，
        /// 表现为「站在两者之间算不出目标、决策树落 Move:0 站桩」。取 0.05 让 1~15m
        /// （ViewRange）全程保持距离梯度；超距目标本就会被 ClearThreatTargetDistance 清掉。
        /// </summary>
        private const float THREAT_DISTANCE_WEIGHT_MIN = 0.05f;
        private const float THREAT_DISTANCE_WEIGHT_MAX = 2f;
        /// <summary>当前目标粘性：换目标时当前 mainTarget 的有效威胁额外放大，形成滞后区间，避免距离相近时来回切换。</summary>
        private const float CURRENT_TARGET_STICKY_BONUS = 1.1f;

        /// <summary>
        /// 无源受击的警戒值（不知道谁打的，只知道「被打了」）。
        ///
        /// 为什么不塞进 candidateList/threatList：那两个列表都以实体 Id 为键，
        /// 塞一个假 Id 会让 <see cref="SelectTarget"/> 把不存在的实体选成 mainTarget
        /// （AI 转头去追空气），而且 <see cref="ValidateThreat"/> 要求 Id 出现在
        /// EnemySensibles 里，假 Id 每帧都被判失效。所以这里单独累计一个会自然衰减的
        /// 警戒值：AI 会进 Aware/Alert、切警戒姿态，但不锁定任何目标 ——
        /// 这正是「被黑枪打了却没看见人」该有的表现。
        /// </summary>
        private float sourcelessHitTemper;

        protected override void InitInternal()
        {
            base.InitInternal();
            knowledge.CombatComponent.afterBeAttack += AfterBeAttack;
            this.aiComponent = knowledge.Entity.GetComponent<AIComponent>();
        }

        protected override void ClearInternal()
        {
            if (knowledge.CombatComponent != null)
                knowledge.CombatComponent.afterBeAttack -= AfterBeAttack;
            base.ClearInternal();
            foreach (var item in candidateList)
            {
                item.Value.Dispose();
            }
            candidateList.Clear();
            threatList.Clear();
            aiComponent = null;
            forceLeaveCombat = false;
            sourcelessHitTemper = 0f;
            topThreat = null;
            mainTarget = null;
        }

        /// <summary>
        /// 受击后的仇恨归因。
        ///
        /// 近战：攻击者就是攻击者，直接记仇恨。
        ///
        /// 子弹：攻击者取决于配置（AttackTargetting=Owner 解析到射手，配 Self 就是子弹本体），
        /// 统一用 <see cref="AttackResult.OriginOwnerId"/> 求真实来源，再看<b>此刻看不看得见射手</b>：
        /// - 看得见 → 归因到射手，走正常仇恨；
        /// - 看不见（隔墙、背后、超出视野，或者来源压根解析不出来）→ 记为无源伤害：
        ///   只抬警戒、不产生仇恨目标。否则 AI 会凭空锁定一个它根本不知道在哪的敌人，
        ///   表现为「隔墙锁人」「背后被打了立刻转身反打」这种全知全能。
        /// </summary>
        private void AfterBeAttack(AttackResult result, CombatComponent other)
        {
            var attackerEntity = other != null ? other.GetParent<Entity>() : null;

            if (!result.IsBullet)
            {
                if (attackerEntity is Unit meleeUnit)
                    AddHitThreat(meleeUnit, result);
                return;
            }

            var origin = TargetHelper.ResolveAttackOrigin(attackerEntity, knowledge.Entity, result);
            if (origin is Unit shooter && KnowHitSource(shooter))
            {
                AddHitThreat(shooter, result);
                return;
            }

            RecordSourcelessHit(origin, result);
        }

        private void AddHitThreat(Unit unit, AttackResult result)
        {
            ExternalAddCandidate(unit.Id, unit.Position, ThreatAddReason.Hit, result.FinalRealDamage);
            ExternalAddThreat(unit.Id, unit.Position, ThreatAddReason.Hit, result.FinalRealDamage);
            ForceEnterCombat();
        }

        /// <summary>
        /// 「这一下是谁打的」对 AI 是不是已知的。
        ///
        /// 看得见一定算知道；此外 FeelRange（全方位近身感知）以内也算 —— 被人贴脸打了一枪
        /// 还坚称「不知道谁打的」不符合直觉。两者都没有就认作无源。
        /// </summary>
        private bool KnowHitSource(Unit shooter)
        {
            var distance = Vector3.Distance(knowledge.CurrentPos, shooter.Position);
            if (distance <= knowledge.SensingKnowledge.FeelRange) return true;
            // 视觉判定只对 Actor 成立（需要有模型高度、可被瞄准）；纯逻辑单位（如子弹本体
            // 被当成来源的情况）谈不上「看见」，直接按无源处理
            return shooter is Actor shooterActor && knowledge.CanSee(shooterActor);
        }

        /// <summary>
        /// 无源受击：知道「被打中了」，但不知道是谁（或者太远懒得理会）。
        ///
        /// <see cref="AISensingKnowledge.SourcelessHitAttractionRange"/> 在这里量的是
        /// 「来源离自己多远」：来源未知时用命中点（就打在自己身上，等于必然触发），
        /// 来源已知但看不见时用射手位置，和这条配置原本的口径一致。
        /// </summary>
        private void RecordSourcelessHit(Entity origin, AttackResult result)
        {
            // 起点解析不出来（OriginOwnerId=0 且攻击者是子弹本体）时，退化用命中点：
            // 那一点就在自己身上，距离恒为 0，等于「必然注意到」。
            var originPos = origin is SceneEntity originEntity ? originEntity.Position : result.HitInfo.HitPos;
            if (Vector3.Distance(knowledge.CurrentPos, originPos) > knowledge.SensingKnowledge.SourcelessHitAttractionRange)
                return;

            // 和无源受击的警戒值同口径累加伤害：打得越疼越警觉，衰减后自然平静
            sourcelessHitTemper = Mathf.Min(sourcelessHitTemper + result.FinalRealDamage,
                ThreatInfo.TEMPERVAL_MAX);
        }

        protected override void UpdateMainThreadInternal()
        {
            if (!knowledge.ThreatKnowledge.Config.Enable)
                return;

            UpdateCandidateList();

            UpdateThreatList();

            SelectTarget();

            UpdateAIKnowledges();

        }

        /// <summary>
        /// 外部调用直接增加指定threat仇恨值
        /// </summary>
        /// <param name="targetID"></param>
        /// <param name="pos"></param>
        /// <param name="reason"></param>
        /// <param name="threatIncrementAmount"></param>
        public void ExternalAddThreat(long targetID, Vector3 pos, ThreatAddReason reason, float threatIncrementAmount)
        {
            if (threatList.TryGetValue(targetID, out var target))
            {
                target.IncreaseThreat(threatIncrementAmount);
            }
            else
            {
                ThreatInfo info = ThreatInfo.Create(targetID, pos, reason);
                info.IncreaseThreat(threatIncrementAmount);
                threatList.Add(info.Id, info);
            }
        }

        public void ExternalAddCandidate(long targetID, Vector3 pos, ThreatAddReason reason, float temperatureIncrementAmount)
        {
            //调用AISensingUpdater.CanSignalBeNoticed()方法进行check 是否能加入感知列表
            if (candidateList.TryGetValue(targetID, out var target))
            {
                target.ThreatPos = pos;
                target.IncreaseTemper(temperatureIncrementAmount);
            }
            else
            {
                ThreatInfo info = ThreatInfo.Create(targetID, pos, reason);
                info.IncreaseTemper(temperatureIncrementAmount);
                candidateList.Add(info.Id, info);
            }
        }

        /// <summary>
        /// 更新警戒队列
        /// </summary>
        private void UpdateCandidateList()
        {
            if (forceLeaveCombat)
            {
                forceLeaveCombat = false;
                foreach (var item in candidateList)
                {
                    item.Value.Dispose();
                }
                candidateList.Clear();
                threatList.Clear();
                sourcelessHitTemper = 0f;
                return;
            }
            UpdateCandidateFromSensibles();
            var timeNow = GameTimerManager.Instance.GetTimeNow();
            var deltaTime = GameTimerManager.Instance.GetDeltaTime();
            foreach (var candidate in candidateList)
            {
                var addReason = candidate.Value.AddReason;
                float distanceToCandidate = Vector3.Distance(candidate.Value.ThreatPos, knowledge.CurrentPos);
                float temperatureAmount;

                switch (addReason)
                {
                    case ThreatAddReason.Vision:
                        candidate.Value.LastSeenTime = timeNow;
                        var viewAttenuation = knowledge.ThreatKnowledge.ViewAttenuation;
                        float viewAttenuationAmount = 1;
                        if(viewAttenuation!=null)
                        {
                            viewAttenuationAmount = viewAttenuation.Evaluate(distanceToCandidate);
                        }
                        //TODO 加上感知随机偏差系数
                        temperatureAmount = knowledge.ThreatKnowledge.ViewThreatGrowRate * deltaTime * viewAttenuationAmount / 1000;
                        candidate.Value.IncreaseTemper(temperatureAmount);
                        break;
                    case ThreatAddReason.Feel:
                        candidate.Value.LastFeelTime = timeNow;
                        var hearAttenuation = knowledge.ThreatKnowledge.HearAttenuation;
                        float hearAttenuationAmount = 1;
                        if(hearAttenuation!=null)
                        {
                            hearAttenuationAmount = hearAttenuation.Evaluate(distanceToCandidate);
                        }
                        //TODO 加上感知随机偏差系数
                        temperatureAmount = knowledge.ThreatKnowledge.FeelThreatGrowRate * deltaTime * hearAttenuationAmount / 1000;
                        candidate.Value.IncreaseTemper(temperatureAmount);
                        break;
                }
            }

            knowledge.Temperature = 0f;
            foreach (var item in candidateList)
            {
                var candidate = item.Value;

                knowledge.Temperature = knowledge.Temperature > candidate.Temperature
                    ? knowledge.Temperature : candidate.Temperature;
            }

            // 无源受击的警戒值也参与总警戒：否则「被打了一枪但没看见人」的这一下，
            // 会在本帧重算 Temperature 时被抹掉（它不在 candidateList 里）。
            // 衰减用同一个 ThreatDecreaseSpeed，但不受下面「仅 Alert 以下才衰减」的约束 ——
            // 它没有目标可追，一直挂在 Alert 没有意义。
            if (sourcelessHitTemper > 0f)
            {
                if (sourcelessHitTemper > knowledge.Temperature) knowledge.Temperature = sourcelessHitTemper;
                sourcelessHitTemper -= knowledge.ThreatKnowledge.Config.ThreatDecreaseSpeed * deltaTime / 1000;
                if (sourcelessHitTemper < 0f) sourcelessHitTemper = 0f;
            }

            if (knowledge.Temperature < ThreatInfo.TEMPERVAL_ALERT)
            {
                float decreaseTemperatureAmount = knowledge.ThreatKnowledge.Config.ThreatDecreaseSpeed * deltaTime / 1000;
                using (ListComponent<long> temp = ListComponent<long>.Create())
                {
                    foreach (var kv in candidateList)
                    {
                        var candidate = kv.Value;
                        candidate.DecreaseTemper(decreaseTemperatureAmount);
                        if (!ValidateCandidate(candidate))
                        {
                            var key = kv.Key;
                            temp.Add(key);
                        }
                    }
                    for (int i = 0; i < temp.Count; i++)
                    {
                        var key = temp[i];
                        var candidate = candidateList[key];
                        candidateList.Remove(key);
                        threatList.Remove(key);
                        candidate.Dispose();
                    }
                }
            }
        }

        /// <summary>
        /// 从感知模块中更新感知对象的信息
        /// </summary>
        private void UpdateCandidateFromSensibles()
        {
            var sensibles = knowledge.SensingKnowledge.EnemySensibles;

            if (sensibles == null)
                return;

            foreach (var sensible in sensibles)
            {
                //防守区域范围
                if(!knowledge.DefendAreaKnowledge.IsInDefendRange) continue;
                
                float distanceToSensible = sensible.Value.Distance;
                var feelRange = knowledge.SensingKnowledge.FeelRange;
                if (distanceToSensible <= feelRange)//Feel
                {
                    ProcessSensible(sensible.Value, ThreatAddReason.Feel);
                }
                else if (knowledge.SensingKnowledge.EnableVision)//Vision
                {
                    ProcessSensible(sensible.Value, ThreatAddReason.Vision);
                }
            }
        }

        private void UpdateAIKnowledges()
        {
            knowledge.ThreatKnowledge.ReachAwareThisFrame = false;
            knowledge.ThreatKnowledge.ReachAlertThisFrame = false;

            bool threatLevelChange = false;
            
            if ((knowledge.Temperature < ThreatInfo.TEMPERVAL_AWARE) && knowledge.ThreatLevel != ThreatLevel.Unaware)
            {
                threatLevelChange = true;
                
                knowledge.ThreatLevel = ThreatLevel.Unaware;
                
            }

            if ((knowledge.Temperature > ThreatInfo.TEMPERVAL_AWARE
                && knowledge.Temperature < ThreatInfo.TEMPERVAL_ALERT)
                && knowledge.ThreatLevel != ThreatLevel.Aware)
            {
                threatLevelChange = knowledge.ThreatLevel!=ThreatLevel.Aware;

                knowledge.ThreatKnowledge.ReachAwareThisFrame = true;
                knowledge.ThreatLevel = ThreatLevel.Aware;
            }
            
            if (knowledge.Temperature >= ThreatInfo.TEMPERVAL_ALERT && knowledge.ThreatLevel != ThreatLevel.Alert)
            {
                threatLevelChange = knowledge.ThreatLevel!=ThreatLevel.Alert;
                
                knowledge.ThreatKnowledge.ReachAlertThisFrame = true;
                knowledge.ThreatLevel = ThreatLevel.Alert;
            }

            if (threatLevelChange)
            {
                aiComponent.OnThreatLevelChanged?.Invoke(knowledge.ThreatLevelOld, knowledge.ThreatLevel);
                knowledge.Entity?.GetComponent<PoseFSMComponent>()?
                    .SetData(FSMConst.Alertness, (int)knowledge.ThreatLevel);
                knowledge.CombatComponent.SetCombatState(knowledge.ThreatLevel == ThreatLevel.Alert);
            }

            knowledge.ThreatKnowledge.MainThreat = mainTarget;
        }
        
        private bool ValidateCandidate(ThreatInfo candidate)
        {
            if (candidate.Temperature <= ThreatInfo.TEMPERVAL_CLERAR)
                return false;
            return true;
        }


        /// <summary>
        /// 处理感知目标,根据传入的Threat Add Reason 计算对应的增长
        /// </summary>
        private void ProcessSensible(SensibleInfo sensible, ThreatAddReason sourceType)
        {
            if (!candidateList.ContainsKey(sensible.SensibleID))
            {
                ThreatInfo threatInfo = ThreatInfo.Create(sensible.SensibleID, sensible.Position, sourceType);
                threatInfo.ThreatPos = sensible.Position;
                candidateList.TryAdd(threatInfo.Id, threatInfo);
            }
            else
            {
                candidateList[sensible.SensibleID].ThreatPos = sensible.Position;
                candidateList[sensible.SensibleID].AddReason = sourceType;
            }
        }

        /// <summary>
        /// 更新仇恨列表
        /// </summary>
        private void UpdateThreatList()
        {
            if (knowledge.Temperature < ThreatInfo.TEMPERVAL_ALERT)
            {
                if (threatList.Count > 0)
                    threatList.Clear();
                return;
            }
            var deltaTime = GameTimerManager.Instance.GetDeltaTime();
            var decreaseThreat = deltaTime * knowledge.ThreatKnowledge.Config.ThreatDecreaseSpeed / 1000;
            foreach (var kv in threatList)
            {
                if (!ValidateThreat(kv.Value))
                {
                    kv.Value.DecreaseThreat(decreaseThreat);
                }
            }
            foreach (var candidate in candidateList)
            {
                if (threatList.ContainsKey(candidate.Value.Id))
                    continue;
                // 入表威胁值用「入表瞬间的全局温度」而非目标自身温度。
                // 全场已被某个高威胁目标顶到 Alert 后，后进目标自身温度可能还很低，
                // 记自身温度会把威胁值定格在低位，永远抢不到 mainTarget。
                // 全局温度 >= Alert 说明 AI 已进入战斗，所有在场敌人按同一基准计入威胁；
                // 目标间的区分交给 SelectTarget 的距离权重，而不是入表时机。
                candidate.Value.IncreaseThreat(knowledge.Temperature);
                threatList.Add(candidate.Value.Id, candidate.Value);
            }
            
            using (ListComponent<long> temp = ListComponent<long>.Create())
            {
                foreach (var kv in threatList)
                {
                    if (kv.Value.ThreatValue <= ThreatInfo.THREATVAL_THREATLOST)
                    {
                        temp.Add(kv.Key);
                    }
                }
                for (int i = 0; i < temp.Count; i++)
                {
                    var key = temp[i];
                    InternalRemoveThreat(key);
                }
            }
        }

        /// <summary>
        /// 有效威胁 = 威胁值 × 距离权重。以 FeelRange（全向近身感知距离）为基准：
        /// 近身内越近权重越高，超出后按基准/距离衰减。所有威胁目标一律走同一规则 —— 谁近就打谁。
        /// </summary>
        private float GetEffectiveThreat(ThreatInfo threat)
        {
            var entity = knowledge.Entity;
            var feelRange = knowledge.SensingKnowledge.FeelRange;
            if (entity == null || feelRange <= 0f)
                return threat.ThreatValue;

            var distance = Vector3.Distance(entity.Position, threat.ThreatPos);
            var weight = Mathf.Clamp(feelRange / Mathf.Max(distance, 0.1f),
                THREAT_DISTANCE_WEIGHT_MIN, THREAT_DISTANCE_WEIGHT_MAX);
            return threat.ThreatValue * weight;
        }

        private void SelectTarget()
        {
            if (threatList.Count <= 0)
            {
                topThreat = null;
                mainTarget = null;
            }
            else
            {
                bool isThreatTargetChanged = false;

                long oldThreatTargetID = -1;

                topThreat = null;
                var topEffectiveThreat = 0f;
                foreach (var item in threatList)
                {
                    var effective = GetEffectiveThreat(item.Value);
                    if (topThreat == null || effective > topEffectiveThreat)
                    {
                        topThreat = item.Value;
                        topEffectiveThreat = effective;
                    }
                }

                if (mainTarget != topThreat)
                {
                    // 当前目标带粘性加权：只有新目标的有效威胁明显超过它才切换。
                    // 距离相近时形成滞后区间，避免 AI 因距离抖动在两个目标间反复转向。
                    var mainEffectiveThreat = mainTarget != null
                        ? GetEffectiveThreat(mainTarget) * CURRENT_TARGET_STICKY_BONUS
                        : 0f;
                    if (mainTarget == null || topEffectiveThreat > mainEffectiveThreat)
                    {
                        oldThreatTargetID = mainTarget != null ? mainTarget.Id : -1;
                        mainTarget = topThreat;
                        isThreatTargetChanged = true;
                    }
                }

                if (isThreatTargetChanged && mainTarget != null)
                {
                    aiComponent.OnThreatTargetChanged?.Invoke(oldThreatTargetID, mainTarget.Id);
                }
            }
        }
        
        /// <summary>
        /// 判断是否依旧满足Threat对象
        /// </summary>
        /// <param name="threatInfo"></param>
        /// <returns></returns>
        private bool ValidateThreat(ThreatInfo threatInfo)
        {
            var sensibles = knowledge.SensingKnowledge.EnemySensibles;
            if (!sensibles.ContainsKey(threatInfo.Id))
            {
                return false;
            }
            var timeNow = GameTimerManager.Instance.GetTimeNow();
            var distanceFromBorn = Vector3.Distance(knowledge.BornPos, threatInfo.ThreatPos);
            var distanceFromSelf = Vector3.Distance(knowledge.Entity.Position, threatInfo.ThreatPos);
            
            //边缘距离限制
            var edgeRange = knowledge.ThreatKnowledge.Config.ClearThreatEdgeDistance;
            //目标距离限制
            var maxTargetDistance = knowledge.ThreatKnowledge.Config.ClearThreatTargetDistance;
            var clearThreatTimerByDistance = knowledge.ThreatKnowledge.Config.ClearThreatTimerByDistance;
            
            //超距, 目标与AI距离 > 目标距离限制 , 目标处于(防守区域 + 边缘距离限制)外
            if (distanceFromSelf > maxTargetDistance || distanceFromBorn > edgeRange)
            {
                if (!threatInfo.LctByFarDistance.IsRunning())
                    threatInfo.LctByFarDistance.Start(timeNow);
                if (threatInfo.LctByFarDistance.IsElapsed(timeNow, clearThreatTimerByDistance))
                {
                    return false;
                }
            }
            else
            {
                threatInfo.LctByFarDistance.Reset(timeNow);
            }
            
            //目标离开防守区域
            var clearThreatTimerByOutOfZone = knowledge.ThreatKnowledge.Config.ClearThreatTimerByTargetOutOfZone;
            if (knowledge.ThreatKnowledge.Config.ClearThreatByTargetOutOfZone)
            {
                var target = knowledge.AIManager.GetUnit(threatInfo.Id);
                if (target == null) return true;
                //超界
                if (!knowledge.DefendAreaKnowledge.CheckInDefendArea(target.Position))
                {
                    if (!threatInfo.LctByOutOfZone.IsRunning())
                        threatInfo.LctByOutOfZone.Start(timeNow);
                    if (threatInfo.LctByOutOfZone.IsElapsed(timeNow, clearThreatTimerByOutOfZone))
                    {
                        return false;
                    }
                }
                else
                {
                    threatInfo.LctByOutOfZone.Reset(timeNow);
                }
            }

            return true;
        }

        /// <summary>
        /// 移除威胁对象
        /// </summary>
        /// <param name="id"></param>
        private void InternalRemoveThreat(long id)
        {
            if (threatList.TryGetValue(id,out var threatInfo))
            {
                if (mainTarget != null)
                    if (id == mainTarget.Id)
                    {
                        mainTarget = null;
                    }
                if (topThreat != null)
                    if (id == topThreat.Id)
                    {
                        topThreat = null;
                    }
                threatList.Remove(id);
                candidateList.Remove(id);
                threatInfo.Dispose();
            }
            else
            {
                Log.Info("Threat List dont contain target id {0}.", id);
            }
        }

        public void ForceLeaveCombat()
        {
            forceLeaveCombat = true;
        }

        public void ForceEnterCombat()
        {
            knowledge.Temperature = ThreatInfo.TEMPERVAL_ALERT;
        }
    }
}