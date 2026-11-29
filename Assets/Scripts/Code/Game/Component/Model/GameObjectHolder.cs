using System;
using System.Collections.Generic;
using UnityEngine;

namespace TaoTie
{
    public partial class GameObjectHolder : IDisposable
    {
        protected UnitModelComponent UnitModelComponent { get; private set; }
        /// <summary>
        /// 宿主实体。holder 走对象池：Dispose 会先把 UnitModelComponent 置 null 再回池，
        /// 此时任何异步回调（预加载完成、EnableRenderer 等）再取宿主都必须安全返回 null，
        /// 否则就是 "Object reference not set" 的空引用。
        /// </summary>
        protected Entity parent => UnitModelComponent != null ? UnitModelComponent.GetParent<Entity>() : null;
        protected long Id => parent?.Id ?? 0;

        public EntityComponent EntityComponent;

        public static GameObjectHolder Create(UnitModelComponent unitModel, Transform tranParent)
        {
            GameObjectHolder res = ObjectPool.Instance.Fetch<GameObjectHolder>();
            res.Init(unitModel, tranParent);
            return res;
        }
        
        private void Init(UnitModelComponent unitModel, Transform tranParent)
        {
            UnitModelComponent = unitModel;
            hiddenRendererState = null;
            if(fsm?.DefaultFsm?.CurrentState!=null)
                fsmUseRagDoll = fsm.DefaultFsm.CurrentState.UseRagDoll;
            Messager.Instance.AddListener<float>(0,MessageId.TimeScaleChange,ChangeTimeScale);
            Messager.Instance.AddListener<bool>(Id,MessageId.SetUseRagDoll,FSMSetUseRagDoll);
            Messager.Instance.AddListener<ConfigDie, DieStateFlag>(Id, MessageId.OnBeKill, OnBeKill);
            LoadGameObjectAsync(tranParent).Coroutine();
        }
        
        
        public void Dispose()
        {
            Destroy();
            UnitModelComponent = null;
            ObjectPool.Instance.Recycle(this);
        }
        
        public Transform EntityView;

        private ReferenceCollector collector;

        private Queue<ETTask> waitFinishTask;

        // AnimatorMoveComponent 的 Mono 桥，挂在 Animator 同节点（Unity 只在 Animator 所在 GameObject 上回调 OnAnimatorMove）
        private AnimatorMoveBridge animatorMoveBridge;

        /// <summary>
        /// EnableRenderer(false) 关闭前的 enabled 快照（null = 当前没有隐藏）。
        /// 池按 prefab 路径复用实例：单位把 Renderer 关掉后直接 Dispose，实例带着「全关」的状态回池，
        /// 下一次借出时模型就是隐形的 —— 表现为「逻辑存在但看不见，攻击方在打空气」。
        /// 回收前按快照还原，保证不污染池。
        /// </summary>
        private bool[] hiddenRendererState;

        #region override

        private async ETTask LoadGameObjectAsync(Transform tranParent)
        {
            // 身份必须在 await 之前抓：加载期间 holder 可能被 Dispose（UnitModelComponent 置 null、
            // 实例回池、甚至已被别的单位借走），之后走 parent 属性就是空引用，
            // 而且绝不能再把模型挂到换了主人的 holder 上。
            var unitModel = UnitModelComponent;
            var unit = unitModel != null ? unitModel.GetParent<Unit>() : null;
            if (unit == null) return;

            GameObject obj = await GameObjectPoolManager.GetInstance().GetGameObjectAsync(unit.Config.Perfab);
            if (obj == null) return;
            if (UnitModelComponent != unitModel || unit.IsDispose)
            {
                GameObjectPoolManager.GetInstance().RecycleGameObject(obj);
                return;
            }
            
            Animator = obj.GetComponent<Animator>();
            if (Animator == null)
            {
                Animator = obj.GetComponentInChildren<Animator>();
            }
            if (Animator != null)
            {
                var bridge = Animator.gameObject.GetComponent<AnimatorMoveBridge>();
                if (bridge == null) bridge = Animator.gameObject.AddComponent<AnimatorMoveBridge>();
                animatorMoveBridge = bridge;
            }

            EntityView = obj.transform;
            EntityView.SetParent(tranParent);
            EntityView.localScale = unit.LocalScale;
            EntityView.position = unit.Position;
            EntityView.rotation = unit.Rotation;
            
            if (Animator != null && !string.IsNullOrEmpty(unit.Config.Controller))
            {
                var controller = await
                    ResourcesManager.Instance.LoadAsync<RuntimeAnimatorController>(unit.Config.Controller);
                // 第二次 await 期间同样可能被回收/复用：此时 Destroy 已经把 EntityView 还池、Animator 置空，
                // 新加载回来的 controller 没人用，成对 Release 掉直接退出。
                if (UnitModelComponent != unitModel || unit.IsDispose || Animator == null)
                {
                    if (controller != null) ResourcesManager.Instance.ReleaseAsset(controller);
                    return;
                }
                Animator.runtimeAnimatorController = controller;
                Animator.speed = GameTimerManager.Instance.GetTimeScale();
                var fsm = unit.GetComponent<FsmComponent>();
                if (fsm != null && fsm.Config.ParamDict != null)
                {
                    foreach (var item in fsm.Config.ParamDict)
                    {
                        var para = item.Value;
                        if (para is ConfigParamBool paramBool)
                        {
                            SetData(paramBool.Key, fsm.GetBool(paramBool.Key), false);
                        }
                        else if (para is ConfigParamFloat paramFloat)
                        {
                            SetData(paramFloat.Key, fsm.GetFloat(paramFloat.Key));
                        }
                        else if (para is ConfigParamInt paramInt)
                        {
                            SetData(paramInt.Key, fsm.GetInt(paramInt.Key));
                        }
                        else if (para is ConfigParamTrigger paramTrigger)
                        {
                            SetData(paramTrigger.Key, fsm.GetBool(paramTrigger.Key), true);
                        }
                    }

                    for (int i = 0; i < fsm.Fsms.Length; i++)
                    {
                        CrossFade(fsm.Fsms[i].CurrentState.Name, fsm.Fsms[i].Config.LayerIndex);
                    }
                }
            }
            
            collector = obj.GetComponent<ReferenceCollector>();
            var ec = obj.GetComponent<EntityComponent>();
            if (ec == null) ec = obj.AddComponent<EntityComponent>();
            EntityComponent = ec;
            long entityId = unit.Id;
            ec.Id = entityId;
            ec.EntityType = unit.Type;
            ec.HolderIndex = 0;
            if (unit is Actor actor)
            {
                ec.CampId = actor.CampId;
            }
            
            Messager.Instance.AddListener<string, float, int, float>(entityId, MessageId.CrossFadeInFixedTime,
                CrossFadeInFixedTime);
            Messager.Instance.AddListener<string, int>(entityId, MessageId.SetAnimDataInt, SetData);
            Messager.Instance.AddListener<string, float>(entityId, MessageId.SetAnimDataFloat, SetData);
            Messager.Instance.AddListener<string, bool, bool>(entityId, MessageId.SetAnimDataBool, SetData);
            Messager.Instance.AddListener(entityId, MessageId.CheckLeftOrRight, CheckLeftOrRightFoot);
            Messager.Instance.AddListener<Vector3>(entityId, MessageId.CheckAngleVF, CheckAngleVF);
            UpdateRagDollState();
            if (waitFinishTask != null)
            {
                while (waitFinishTask.TryDequeue(out var task))
                {
                    task.SetResult();
                }

                waitFinishTask = null;
            }
            
        }
        

        private void Destroy()
        {
            if (animatorMoveBridge != null)
            {
                animatorMoveBridge.OnAnimatorMoveEvt = null;
                animatorMoveBridge = null;
            }
            Messager.Instance.RemoveListener(Id, MessageId.CheckLeftOrRight, CheckLeftOrRightFoot);
            Messager.Instance.RemoveListener<Vector3>(Id, MessageId.CheckAngleVF, CheckAngleVF);
            Messager.Instance.RemoveListener<float>(0,MessageId.TimeScaleChange,ChangeTimeScale);
            Messager.Instance.RemoveListener<bool>(Id,MessageId.SetUseRagDoll,FSMSetUseRagDoll);
            Messager.Instance.RemoveListener<string, int>(Id, MessageId.SetAnimDataInt, SetData);
            Messager.Instance.RemoveListener<string, float>(Id, MessageId.SetAnimDataFloat, SetData);
            Messager.Instance.RemoveListener<string, bool, bool>(Id, MessageId.SetAnimDataBool, SetData);
            Messager.Instance.RemoveListener<string, float, int, float>(Id, MessageId.CrossFadeInFixedTime,
                CrossFadeInFixedTime);
            Messager.Instance.RemoveListener<ConfigDie, DieStateFlag>(Id, MessageId.OnBeKill, OnBeKill);
            if (EntityComponent != null)
            {
                GameObject.DestroyImmediate(EntityComponent);
                EntityComponent = null;
            }
            if (EntityView != null)
            {
                // 还原隐藏前的渲染状态再回收，否则下一次借出同一 prefab 实例的单位会直接隐形。
                RestoreHiddenRenderer();
                EnableCollider(false);
                GameObjectPoolManager.GetInstance().RecycleGameObject(EntityView.gameObject);
                EntityView = null;
            }

            if (waitFinishTask != null)
            {
                while (waitFinishTask.TryDequeue(out var task))
                {
                    task.SetResult();
                }
                waitFinishTask = null;
            }

            if (Animator != null && Animator.runtimeAnimatorController != null)
            {
                ResourcesManager.Instance.ReleaseAsset(Animator.runtimeAnimatorController);
                Animator.runtimeAnimatorController = null;
                Animator = null;
            }
        }

        #endregion

        #region Event
        private void OnBeKill(ConfigDie configDie, DieStateFlag flag)
        {
            if (parent == null) return;
            if (configDie != null)
            {
                var unit = parent as Unit;
                if (unit == null) return;
                
                //碰撞体
                EnableCollider(false);
                
                //特效
                if (!string.IsNullOrWhiteSpace(configDie.DieDisappearEffect))
                {
                    var res = parent.Parent.CreateEntity<Effect, string, long>(configDie.DieDisappearEffect, configDie.DieDisappearEffectDelay);
                    res.Position = unit.Position;
                    res.Rotation = unit.Rotation;
                    parent.GetOrAddComponent<AttachComponent>().AddChild(res);
                }

                // 死亡动画
                if (configDie.HasAnimatorDie)
                {
                    fsm?.SetData(FSMConst.Die, true);
                }
                
                //布娃娃系统
                if (configDie.UseRagDoll)
                {
                    SetUseRagDoll(configDie.UseRagDoll);
                }
                
                // 消融
                if (configDie.DieShaderData != ShaderData.None)
                {
                   
                }
                
                // 力消失
                if (configDie.DieForceDisappearTime >= 0)
                {
                    EnableRigidbody(false, configDie.DieForceDisappearTime).Coroutine();
                }
            }
        }
        #endregion
        /// <summary>
        /// 等待预制体加载完成，注意判断加载完之后Component是否已经销毁
        /// </summary>
        public async ETTask<bool> WaitLoadGameObjectOver()
        {
            var unitModel = UnitModelComponent;
            var unit = unitModel != null ? unitModel.GetParent<Entity>() : null;
            if (unit == null) return false;
            if (EntityView == null)
            {
                ETTask task = ETTask.Create(true);
                if (waitFinishTask == null)
                    waitFinishTask = new Queue<ETTask>();
                waitFinishTask.Enqueue(task);
                await task;
                // 等锁期间 holder 可能已被回收并换了主人：此时"加载完成"对当前调用方已无意义。
                if (UnitModelComponent != unitModel) return false;
            }
            return !unit.IsDispose;
        }

        public T GetCollectorObj<T>(string name) where T : class
        {
            if (collector == null) return null;
            return collector.Get<T>(name);
        }
        
        /// <summary>
        /// 开启或关闭Renderer
        /// </summary>
        /// <param name="enable"></param>
        public async ETTask EnableRenderer(bool enable)
        {
            CoroutineLock coroutineLock = null;
            try
            {
                var unitModel = UnitModelComponent;
                if (unitModel == null) return;
                coroutineLock = await CoroutineLockManager.Instance.Wait(CoroutineLockType.EnableObjView, Id);
                // 加载没完成或 holder 已被回收：EntityView 可能为 null，不能再往下取 Renderer。
                if (!await this.WaitLoadGameObjectOver()) return;
                if (this.EntityView == null) return;
                // 必须带 includeInactive=true：蒙皮/武器常被 GameObject.active 关掉，
                // 默认重载会跳过 inactive 子物体，导致「关掉 N 个、开回少于 N 个」，
                // 残留的 Renderer 永久停在 enabled=false，之后切 active 也救不回来。
                var renders = this.EntityView.GetComponentsInChildren<Renderer>(true);
                // 关闭前存快照：prefab 里本来就有 hidden 的 Renderer（武器/挂件），
                // 回收时不能一律开 true，否则会把本该隐藏的部件也点亮。
                if (!enable && hiddenRendererState == null)
                {
                    hiddenRendererState = new bool[renders.Length];
                    for (int i = 0; i < renders.Length; i++)
                        hiddenRendererState[i] = renders[i].enabled;
                }
                for (int i = 0; i < renders.Length; i++)
                {
                    renders[i].enabled = enable;
                }
                if (enable) hiddenRendererState = null;
            }
            finally
            {
                coroutineLock?.Dispose();
            }
            
        }
        
        /// <summary>
        /// 按 EnableRenderer(false) 时记下的快照还原 Renderer.enabled（同步，回收路径不能 await）。
        /// 快照长度与当前 Renderer 数量不一致时（例如加载期间图元变化）只还原公共前缀，宁少不多。
        /// </summary>
        private void RestoreHiddenRenderer()
        {
            if (hiddenRendererState == null) return;
            if (EntityView == null)
            {
                hiddenRendererState = null;
                return;
            }
            var renders = EntityView.GetComponentsInChildren<Renderer>(true);
            int count = Mathf.Min(renders.Length, hiddenRendererState.Length);
            for (int i = 0; i < count; i++)
            {
                renders[i].enabled = hiddenRendererState[i];
            }
            hiddenRendererState = null;
        }

        /// <summary>
        /// 开启或关闭hitBox
        /// </summary>
        /// <param name="hitBox"></param>
        /// <param name="enable"></param>
        public async ETTask EnableHitBox(string hitBox, bool enable)
        {
            if (!await this.WaitLoadGameObjectOver()) return;
            this.GetCollectorObj<GameObject>(hitBox)?.SetActive(enable);
        }

        public async ETTask EnableRigidbody(bool enable,int delay = 0)
        {
            if (delay > 0) await GameTimerManager.Instance.WaitAsync(delay);
            // 等待返回 false = 加载没完成或 holder 已被回收：EntityView 可能为 null，不能再取组件。
            if (!await this.WaitLoadGameObjectOver()) return;
            if (this.EntityView == null) return;
            var rigidbodys = this.EntityView.GetComponentsInChildren<Rigidbody>();
            for (int i = 0; i < rigidbodys.Length; i++)
            {
                rigidbodys[i].isKinematic = enable;
            }
        }
        
        public void EnableCollider(bool enable)
        {
            var owner = parent;
            if (owner == null || owner.IsDispose) return;
            if (this.EntityView == null) return;
            var collider = this.EntityView.GetComponent<Collider>();
            if(collider!=null) collider.isTrigger = !enable;
        }
    }
}