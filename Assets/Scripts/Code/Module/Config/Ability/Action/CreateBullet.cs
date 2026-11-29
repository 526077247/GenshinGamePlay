using ProtoBuf;
#if ODIN_INSPECTOR
using Sirenix.OdinInspector;
#else
using TaoTie.Inspector;
#endif
using UnityEngine;

namespace TaoTie
{
    /// <summary>
    /// 生成一颗子弹并给它挂上 <see cref="BulletComponent"/>。
    ///
    /// 这个 Action 只做「结构」：生成哪个 Gadget、追踪谁、由谁打出来的。
    /// 子弹的数值一律不在这里配：
    /// · 速度/加速度配在子弹自己的 ConfigActor.Move（MoveComponent 的策略）；
    /// · **命中范围配在子弹自己的 ConfigActor.Trigger**（形状 + 敌我过滤），判定由 TriggerComponent 做，
    ///   这里不读任何半径/偏移参数——判定逻辑只有一份，不在这里再写一遍；
    /// · 塔这类「按个体不同」的参数由创建者通过开火 Ability 的 AbilitySpecials 传下来（BulletSpeed / BulletLifeMs）；
    /// · 伤害完全不经过这里 —— 命中时由射手的攻击 Action（TargetAttackEvent）结算。
    /// </summary>
    [ProtoContract]
    public partial class CreateBullet: CreateGadget
    {
        /// <summary>是否给生成的子弹锁定追踪目标（不追踪就是一颗按出生朝向直线飞的 Gadget）。</summary>
        [ProtoMember(22)] public bool TrackTarget;
        /// <summary>
        /// 追踪目标来源；默认 SelfAttackTarget（射手 CombatComponent 锁定的目标）
        /// </summary>
        [ShowIf(nameof(TrackTarget))]
        [ProtoMember(23)] public AbilityTargetting TrackTargetting = AbilityTargetting.SelfAttackTarget;

        /// <summary>
        /// 命中时执行哪个攻击 Action（由射手来做这一击，伤害数值写在它的 AttackInfo 里）。
        /// 挂在 CreateBullet 下而不是放进 Tick 的 Actions 里：这里只是「发射时带走的攻击配置」，
        /// 放进 Actions 会被 Tick 每帧执行一次，变成"没打中也掉血"。
        /// </summary>
        [ProtoMember(24)] public TargetAttackEvent HitAction;

        protected override void Execute(Entity actionExecuter, ActorAbility ability, ActorModifier modifier, Entity target)
        {
            // 追踪弹没有锁定目标就不生成（避免每帧空转出一颗立刻自毁的子弹）。
            long trackedTargetId = 0L;
            if (TrackTarget)
            {
                using var found = TargetHelper.ResolveTarget(actionExecuter, ability, modifier, target, TrackTargetting);
                if (found.Count > 0 && found[0] != null) trackedTargetId = found[0].Id;
                if (trackedTargetId == 0L) return;
            }

            var res = CreateGadgetInner(actionExecuter, ability, modifier, target);
            if (res == null) return;

            // 子弹是纯弹道，不参与墙扫掠 / 地形 / 角色互斥。
            // 出生点通常在射手身上（Muzzle 挂点），刚生成时和射手的碰撞体是重叠的，
            // 一旦让 MoveComponent 走运行时约束，每帧的脱困（ResolveEmbedding）与墙扫掠投影
            // （ClampWallBlock）都会把前进方向掰成「贴墙滑行」—— 表现就是子弹不朝目标飞、贴着塔拐弯。
            // 只在子弹这一侧关掉，不影响其它单位的移动约束。
            var bulletMove = res.GetComponent<MoveComponent>();
            if (bulletMove != null) bulletMove.SkipConstraint = true;

            // 速度属于「子弹怎么飞」，交给 MoveComponent 的策略；这里只把创建者的覆盖值写进策略。
            ApplyMoveSpeed(res, ability);

            var bullet = res.AddComponent<BulletComponent>();
            // 记录「谁打出的这颗子弹」。取执行者而不是 ability.ApplierID：
            // 子弹技能是挂在子弹自己身上的，ApplierID 拿到的是子弹本身，不是射手。
            // 执行者本身也是子弹时（子弹生子弹）继承上一级 OwnerId，避免链式生成后来源断掉。
            var executerBullet = actionExecuter.GetComponent<BulletComponent>();
            bullet.OwnerId = executerBullet != null && executerBullet.OwnerId != 0
                ? executerBullet.OwnerId
                : actionExecuter.Id;

            // 命中判定不在子弹组件里做：订阅子弹自身 ConfigActor.Trigger 装配出的 TriggerComponent。
            bullet.Setup(trackedTargetId, ability, HitAction);

            // 寿命是创建者能给的最后一项数值；命中范围不在这里覆盖，一律看子弹的 Trigger 配置。
            bullet.Configure(GetSpecial(ability, "BulletLifeMs"));
        }

        /// <summary>
        /// 用创建者给的速度覆盖子弹的移动策略。子弹必须先在 ConfigActor 里配了 Move（否则没有 MoveComponent），
        /// 这里只负责「换数值」而不是「造移动能力」。
        /// </summary>
        private static void ApplyMoveSpeed(Entity bulletEntity, ActorAbility ability)
        {
            float speed = GetSpecial(ability, "BulletSpeed");
            if (speed <= 0f) return;

            var move = bulletEntity.GetComponent<MoveComponent>();
            if (move == null)
            {
                Log.Error($"子弹 {bulletEntity.Id} 没有 MoveComponent：请在子弹的 ConfigActor 里配置 Move（Agent + DefaultStrategy）");
                return;
            }

            move.ChangeStrategy(new ConfigBulletMove
            {
                Speed = speed,
                MaxSpeed = speed,
                MinSpeed = speed,
                // 恒定速度：不给加速度，也不延迟启动。
                AnglerVelocity = new ZeroValue(),
                Acceleration = new SingleValue(0f),
                AccelerationTime = -1,
                Delay = 0,
            });
        }

        /// <summary>读取创建者写在开火 Ability 上的参数；没配返回 0（表示沿用子弹自身配置）。</summary>
        private static float GetSpecial(ActorAbility ability, string key)
        {
            var specials = ability?.Config?.AbilitySpecials;
            if (specials != null && specials.TryGetValue(key, out var value)) return value;
            return 0f;
        }
    }
}
