using System.Collections.Generic;
using UnityEngine;

namespace TaoTie
{
    /// <summary>
    /// 子弹通用状态：记录射手（OwnerId）、追踪目标与寿命。
    ///
    /// 职责边界（重要）：
    /// 1. **位移不由本组件做**。子弹和普通单位一样走 MoveComponent（ConfigBulletMove 等策略），
    ///    速度、加速度、延迟启动这些都配在子弹自己的 ConfigActor.Move 里，或由创建者（开火方）在生成时改写策略。
    /// 2. **命中判定不由本组件做**。进入范围一律交给 <see cref="TriggerComponent"/>：
    ///    形状（ConfigShape）、敌我过滤（TriggerFlag）、高速穿透（CheckRangeType.Lerp）全都配在
    ///    子弹 ConfigActor.Trigger 里，本组件只订阅它的 OnTriggerEvt，收到「打中了谁」就完事——
    ///    自己写 sqrMagnitude 比距离属于重复造轮子，还会漏掉插值穿透、命中点信息。
    ///    锁定过滤也不用单独配：<see cref="TargetId"/> 一旦大于 0，触发器就只认这一个目标（见 <see cref="TryGetLockTargetId"/>）。
    /// 3. **伤害不由本组件配**。命中时把这一击交回射手（OwnerId 指向的实体）身上的攻击 Action
    ///    （<see cref="TargetAttackEvent"/>）执行，伤害值完全由射手的 Ability 配置决定。
    /// 4. 本组件自己只负责一件事：寿命倒计时。
    /// </summary>
    public class BulletComponent: Component,IComponent,IComponent<long>,IUpdate
    {
        public long CreateTime;

        /// <summary>
        /// 打出这颗子弹的实体 Id（射手）。
        ///
        /// 为什么不能只靠 <see cref="AttachComponent.ParentEntity"/>：
        /// 1. 那是弱引用、不参与攻击结算，子弹命中时攻击者可能被解析成子弹自己
        ///    （TargetAttackEvent 直接拿 actionExecuter 当攻击者），此时「射手在哪」彻底丢失；
        /// 2. <see cref="RetreatType.ByOriginOwner"/> 需要的是<b>起点</b>，
        ///    而子弹自身的位置在命中瞬间就在受击者身上，方向会退化成零向量；
        /// 3. 命中结算要回到射手身上执行（伤害由射手配置决定），这里必须有一个稳定的射手 Id。
        /// 0 表示未知（老配置/非子弹链路），调用方需自行兜底。
        /// </summary>
        public long OwnerId;

        /// <summary>
        /// 锁定的目标实体 Id；0 表示不锁定。
        ///
        /// 这一个字段就是「锁定」的全部状态，不另设组件、也不在 ConfigTrigger 上加开关：
        /// 触发器 <see cref="TryGetLockTargetId"/> 看到它 &gt; 0 就只放行这一个目标，
        /// 0 就退化成普通的范围判定（TriggerFlag 决定敌我）。锁定本身不做敌我判断——
        /// 换阵营照打，要不要停火由 TriggerFlag 决定，两层正交。
        /// </summary>
        public long TargetId;
        /// <summary>开火 Ability（射手侧）。命中时用它作为上下文执行射手的攻击 Action。</summary>
        public ActorAbility FireAbility;

        /// <summary>剩余存活时间（ms）。0 表示不限。</summary>
        public float LifeMs;

        /// <summary>当前追踪中的子弹。组件 Destroy 时自动摘除，避免跨场景残留。</summary>
        private static readonly List<BulletComponent> tracked = new List<BulletComponent>();

        /// <summary>从射手的开火 Ability 里带过来的攻击 Action（命中时执行）。</summary>
        private TargetAttackEvent hitAction;

        /// <summary>命中判定用的触发器（子弹 ConfigActor.Trigger 装配出来的那个）。</summary>
        private TriggerComponent trigger;

        /// <summary>
        /// 待结算的命中目标。Trigger 的 Check 在定时器栈里跑，直接在那里销毁实体会让触发器
        /// 后续逻辑（遍历中途）踩到已回收的对象，所以只记下 Id，回到本组件的 Update 里统一结算 + 自毁。
        /// </summary>
        private long hitTargetId;

        /// <summary>本轮结束/场景切换时强制回收所有追踪子弹。</summary>
        public static void ClearAll()
        {
            // 先快照再清空：Dispose 会走组件 Destroy → tracked.Remove(this)，
            // 边遍历边删会导致索引错位。
            var snapshot = tracked.ToArray();
            tracked.Clear();
            for (int i = 0; i < snapshot.Length; i++)
            {
                var b = snapshot[i];
                if (b == null || b.IsDispose) continue;
                var e = b.parent;
                if (e != null && !e.IsDispose) e.Dispose();
            }
        }

        /// <summary>
        /// 每帧只做两件事：结算上一次 Trigger 报上来的命中、寿命倒计时。
        /// </summary>
        public void Update()
        {
            if (IsDispose) return;

            if (hitTargetId != 0)
            {
                var targetId = hitTargetId;
                hitTargetId = 0;
                HitTarget(targetId);
                DisposeSelf();
                return;
            }

            // 锁定目标没了（死亡/离场）：这一发已经没有意义，收掉，别白飞到寿命尽头。
            if (TargetId != 0)
            {
                var target = parent?.Parent?.Get<Entity>(TargetId);
                if (target == null || target.IsDispose)
                {
                    DisposeSelf();
                    return;
                }
            }

            if (LifeMs > 0f)
            {
                LifeMs -= Time.deltaTime * 1000f;
                if (LifeMs <= 0f) DisposeSelf();
            }
        }

        /// <summary>
        /// 由 CreateBullet 装配：射手、锁定目标、命中后的攻击 Action。
        /// 命中判定依赖子弹自身 ConfigActor.Trigger 装配出的 <see cref="TriggerComponent"/>，没配就报错。
        /// 锁定只写本组件的 <see cref="TargetId"/>，触发器看到它 &gt; 0 就只认这个目标。
        /// </summary>
        public void Setup(long targetId, ActorAbility fireAbility, TargetAttackEvent hitAction)
        {
            TargetId = targetId;

            FireAbility = fireAbility;
            this.hitAction = hitAction;

            trigger = parent.GetComponent<TriggerComponent>();
            if (trigger == null)
            {
                Log.Error($"子弹 {parent.Id} 没有 TriggerComponent：命中判定由触发器负责，" +
                          "请在子弹的 ConfigActor 里配置 Trigger（ConfigSphereShape + TriggerFlag）");
                return;
            }

            trigger.OnTriggerEvt += OnTrigger;
            if (!tracked.Contains(this)) tracked.Add(this);
        }

        /// <summary>
        /// 查询实体是否处于「锁定某个目标」的状态。触发器的候选过滤直接用这个：
        /// 拿到 true 就只放行 <paramref name="targetId"/>，拿到 false 就走普通范围判定。
        ///
        /// 只有子弹会锁定（<see cref="BulletComponent"/> 是锁定状态的唯一宿主），
        /// 所以这里按组件取值而不是给实体加接口——<c>Entity.GetComponent&lt;T&gt;</c> 本来也只认组件。
        /// </summary>
        public static bool TryGetLockTargetId(Entity entity, out long targetId)
        {
            targetId = 0;
            if (entity == null || entity.IsDispose) return false;
            var bullet = entity.GetComponent<BulletComponent>();
            if (bullet == null || bullet.IsDispose || bullet.TargetId == 0) return false;
            targetId = bullet.TargetId;
            return true;
        }

        /// <summary>创建者覆盖子弹寿命（ms），0 表示不限。</summary>
        public void Configure(float lifeMs = 0f)
        {
            LifeMs = lifeMs;
        }

        /// <summary>触发器报「有单位进入范围」：只记目标，结算留给 Update。</summary>
        private void OnTrigger(long entityId)
        {
            if (IsDispose || hitTargetId != 0) return;
            // 兜底：触发器已经按 Enemy 过滤过，这里再挡一次射手自己，避免阵营配错时自伤。
            if (entityId == OwnerId) return;
            hitTargetId = entityId;
        }

        /// <summary>
        /// 命中结算：不在子弹这一侧造伤害，而是回到射手身上执行它的攻击 Action，
        /// 伤害值、暴击、元素、削韧全部由射手的 Ability 配置决定（子弹只提供「打中了谁」）。
        /// </summary>
        private void HitTarget(long targetId)
        {
            var em = parent?.Parent;
            if (em == null) return;

            var owner = OwnerId != 0 ? em.Get<Entity>(OwnerId) : null;
            if (owner == null || owner.IsDispose)
            {
                // 射手已不在（换轮/撤退）：这一发直接作废，不能拿子弹自己当攻击者结算。
                return;
            }

            if (hitAction == null)
            {
                Log.Error("子弹命中时没有攻击 Action：请在 CreateBullet 的 HitAction 上配置 TargetAttackEvent");
                return;
            }

            var target = em.Get<Entity>(targetId);
            if (target == null || target.IsDispose) return;

            // executer = 射手：Action 里的 Self 就是射手，目标由 TargetAttackEvent 自己按 Target 取。
            hitAction.DoExecute(owner, FireAbility, null, target);
        }

        private void DisposeSelf()
        {
            tracked.Remove(this);
            var e = parent;
            if (e != null && !e.IsDispose) e.Dispose();
        }

        #region IComponent

        public void Init()
        {
            CreateTime = GameTimerManager.Instance.GetTimeNow();
        }
        public void Init(long time)
        {
            CreateTime = time;
        }
        public void Destroy()
        {
            tracked.Remove(this);
            // 先退订再清引用：Trigger 的 Check 回调里也不会再摸到已回收的子弹组件。
            if (trigger != null)
            {
                trigger.OnTriggerEvt -= OnTrigger;
                trigger = null;
            }
            CreateTime = default;
            OwnerId = default;
            FireAbility = null;
            hitAction = null;
            hitTargetId = default;
            TargetId = default;
            LifeMs = default;
        }

        #endregion
    }
}
