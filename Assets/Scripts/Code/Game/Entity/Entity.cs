using System;
using System.Collections.Generic;


namespace TaoTie
{
    public abstract class Entity : IDisposable
    {
        [Timer(TimerType.DelayDestroyEntity)]
        public class DelayDestroyEntityTimer : ATimer<Entity>
        {
            public override void Run(Entity self)
            {
                try
                {
                    self.Dispose();
                }
                catch (Exception e)
                {
                    Log.Error($"move timer error: {self.Id}\n{e}");
                }
            }
        }
        
        public long Id { get; private set; }
        public bool IsDispose { get; private set; }
        public EntityManager Parent { get; private set; }
        public abstract EntityType Type { get; }
        public long CreateTime { get; private set; }

        private long delayDestroyTimerId;
        #region override

        public void Dispose()
        {
            if (IsDispose) return;
            IsDispose = true;
            if (delayDestroyTimerId != 0) GameTimerManager.Instance.Remove(ref delayDestroyTimerId);

            // 无 name 组件：单层字典，遍历销毁（跳过 baseType 键的重复项）。
            foreach (var kv in Components)
            {
                var comp = kv.Value;
                if (comp == null || kv.Key != comp.GetType()) continue;
                comp.BeforeDestroy();
                (comp as IComponentDestroy)?.Destroy();
                comp.AfterDestroy();
            }

            // 有 name 组件（多例）：双层字典 (Type -> name -> Component)，同样跳过 baseType 键的重复项。
            if (NamedComponents != null)
            {
                foreach (var typePair in NamedComponents)
                {
                    var byName = typePair.Value;
                    if (byName == null) continue;
                    foreach (var namePair in byName)
                    {
                        var comp = namePair.Value;
                        if (comp == null || typePair.Key != comp.GetType()) continue;
                        comp.BeforeDestroy();
                        (comp as IComponentDestroy)?.Destroy();
                        comp.AfterDestroy();
                    }
                }
            }

            Components.Dispose();
            Components = null;
            NamedComponents?.Clear();
            NamedComponents = null;
            OtherComponents.Dispose();
            OtherComponents = null;
            BaseType.Dispose();
            BaseType = null;
            (this as IEntityDestroy)?.Destroy();
            Parent?.Remove(this);
            Parent = null;
            CreateTime = 0;
            ObjectPool.Instance.Recycle(this);
        }

        public void BeforeInit(EntityManager um)
        {
            Parent = um;
            Id = IdGenerater.Instance.GenerateInstanceId();
            IsDispose = false;
            Components = DictionaryComponent<Type, Component>.Create();
            NamedComponents = null; // 惰性创建：多数实体没有 name 组件，不为空表买单
            OtherComponents = DictionaryComponent<Type, Component>.Create();
            BaseType = DictionaryComponent<Component, BaseTypeEntry>.Create();
            CreateTime = GameTimerManager.Instance.GetTimeNow();
        }

        #endregion



        #region 扩展数据

        /// <summary>
        /// 自己挂载的<b>无 name</b> 组件（单例轨道）。Type→Component。
        /// 挂了 baseType 的组件会额外占一个 baseType 键，指向同一实例。
        /// </summary>
        protected DictionaryComponent<Type, Component> Components;
        /// <summary>
        /// 自己挂载的<b>有 name</b> 组件（多例轨道）。(Type, name)→Component，惰性创建。
        /// name 由调用方给语义：LuaComponent 用「Lua 模块名」，同一实体即可挂多个不同模块。
        /// </summary>
        protected UnOrderDoubleKeyDictionary<Type, string, Component> NamedComponents;
        /// <summary>
        /// 添加共用其他人的Component，不处理生命周期
        /// </summary>
        protected DictionaryComponent<Type, Component> OtherComponents;
        /// <summary>
        /// 组件实例 → 它额外占用的 baseType 键（RemoveComponent / Dispose 时据此清掉重复键）
        /// </summary>
        protected DictionaryComponent<Component, BaseTypeEntry> BaseType;

        /// <summary>组件挂了 baseType 时记录（baseType, name），RemoveComponent 时据此清理基类键。</summary>
        protected struct BaseTypeEntry
        {
            public Type BaseType;
            public string Name;
        }

        /// <summary>判断 (type, name) 是否已挂载组件。name 空查单例轨道、非空查多例轨道。</summary>
        private bool ContainComponent(Type type, string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return Components.ContainsKey(type);
            }
            return NamedComponents != null && NamedComponents.ContainSubKey(type, name);
        }

        /// <summary>把组件写入对应轨道（name 空→单例，非空→多例），并记录 name 供实例反查。</summary>
        private void AddComponentDict(Type type, string name, Component data, Type baseType)
        {
            if (string.IsNullOrEmpty(name))
            {
                Components[type] = data;
                if (baseType != null)
                {
                    Components[baseType] = data;
                    BaseType.Add(data, new BaseTypeEntry { BaseType = baseType, Name = string.Empty });
                }
            }
            else
            {
                if (NamedComponents == null)
                    NamedComponents = new UnOrderDoubleKeyDictionary<Type, string, Component>();
                NamedComponents.Add(type, name, data);
                if (baseType != null)
                {
                    NamedComponents.Add(baseType, name, data);
                    BaseType.Add(data, new BaseTypeEntry { BaseType = baseType, Name = name });
                }
            }
            data.Name = name;
        }

        public T AddComponent<T>(Type baseType = null) where T : Component
        {
            return AddComponent<T>(string.Empty, baseType);
        }

        public T AddComponent<T>(string name, Type baseType = null) where T : Component
        {
            if (IsDispose) return null;
            if (baseType != null && ContainComponent(baseType, name))
            {
                Log.Error($"重复添加{baseType.Name}(name={name})");
                return default;
            }
            Type type = TypeInfo<T>.Type;
            if (ContainComponent(type, name))
            {
                Log.Error($"重复添加{type.Name}(name={name})");
                return default;
            }

            T data = ObjectPool.Instance.Fetch(type) as T;
            data.BeforeInit(this);
            AddComponentDict(type, name, data, baseType);
            if (data is IComponent comp)
                comp.Init();
            data.AfterInit();
            return data;
        }

        public T AddComponent<T, P1>(P1 p1, Type baseType = null) where T : Component, IComponent<P1>
        {
            return AddComponent<T, P1>(string.Empty, p1, baseType);
        }

        public T AddComponent<T, P1>(string name, P1 p1, Type baseType = null) where T : Component, IComponent<P1>
        {
            if (IsDispose) return null;
            if (baseType != null && ContainComponent(baseType, name))
            {
                Log.Error($"重复添加{baseType.Name}(name={name})");
                return default;
            }
            Type type = TypeInfo<T>.Type;
            if (ContainComponent(type, name))
            {
                Log.Error($"重复添加{type.Name}(name={name})");
                return default;
            }

            T data = ObjectPool.Instance.Fetch(type) as T;
            data.BeforeInit(this);
            AddComponentDict(type, name, data, baseType);
            data.Init(p1);
            data.AfterInit();
            return data;
        }

        public T AddComponent<T, P1, P2>(P1 p1, P2 p2) where T : Component, IComponent<P1, P2>
        {
            return AddComponent<T, P1, P2>(string.Empty, p1, p2);
        }

        public T AddComponent<T, P1, P2>(string name, P1 p1, P2 p2) where T : Component, IComponent<P1, P2>
        {
            if (IsDispose) return null;
            Type type = TypeInfo<T>.Type;
            if (ContainComponent(type, name))
            {
                Log.Error($"重复添加{type.Name}(name={name})");
                return default;
            }

            T data = ObjectPool.Instance.Fetch(type) as T;
            data.BeforeInit(this);
            AddComponentDict(type, name, data, null);
            data.Init(p1, p2);
            data.AfterInit();
            return data;
        }

        public T AddComponent<T, P1, P2, P3>(P1 p1, P2 p2, P3 p3) where T : Component, IComponent<P1, P2, P3>
        {
            return AddComponent<T, P1, P2, P3>(string.Empty, p1, p2, p3);
        }

        public T AddComponent<T, P1, P2, P3>(string name, P1 p1, P2 p2, P3 p3) where T : Component, IComponent<P1, P2, P3>
        {
            if (IsDispose) return null;
            Type type = TypeInfo<T>.Type;
            if (ContainComponent(type, name))
            {
                Log.Error($"重复添加{type.Name}(name={name})");
                return default;
            }

            T data = ObjectPool.Instance.Fetch(type) as T;
            data.BeforeInit(this);
            AddComponentDict(type, name, data, null);
            data.Init(p1, p2, p3);
            data.AfterInit();
            return data;
        }

        /// <summary>
        /// 获取自身或绑定他人的组件
        /// </summary>
        /// <param name="includeOther">包括绑定他人的？</param>
        /// <typeparam name="T"></typeparam>
        /// <returns></returns>
        public T GetComponent<T>(bool includeOther = true) where T : Component, IComponentDestroy
        {
            return GetComponent<T>(string.Empty, includeOther);
        }

        /// <summary>
        /// 按 name 取组件。name 空→单例轨道；非空→多例轨道。
        /// LuaComponent 的 name 是「Lua 模块名」，一个实体因此能挂多个不同模块。
        /// </summary>
        public T GetComponent<T>(string name, bool includeOther = true) where T : Component, IComponentDestroy
        {
            if (IsDispose) return null;
            Type type = TypeInfo<T>.Type;
            if (includeOther && OtherComponents.TryGetValue(type, out var res))
            {
                if (res.IsDispose)
                {
                    OtherComponents.Remove(type);
                }
                else
                {
                    return (T) res;
                }
            }

            if (string.IsNullOrEmpty(name))
            {
                if (Components.TryGetValue(type, out res))
                {
                    return (T) res;
                }
            }
            else if (NamedComponents != null && NamedComponents.TryGetValue(type, name, out res))
            {
                return (T) res;
            }

            // Log.Error($"不存在{type.Name}");
            return default;
        }

        /// <summary>
        /// 取某类型挂载的所有组件实例。无 name 单例 + 有 name 多例合并返回。
        /// </summary>
        public List<T> GetComponents<T>() where T : Component, IComponentDestroy
        {
            if (IsDispose) return null;
            Type type = TypeInfo<T>.Type;
            List<T> list = null;

            // 无 name 单例
            if (Components.TryGetValue(type, out var single) && single is T s)
            {
                list = new List<T> { s };
            }

            // 有 name 多例
            if (NamedComponents != null && NamedComponents.TryGetDic(type, out var byName) && byName != null)
            {
                foreach (var kv in byName)
                {
                    if (kv.Value is T t)
                    {
                        if (list == null) list = new List<T>();
                        list.Add(t);
                    }
                }
            }
            return list;
        }

        public T GetOrAddComponent<T>() where T : Component, IComponent
        {
            if (IsDispose) return null;
            Type type = TypeInfo<T>.Type;
            if (Components.TryGetValue(type, out var res))
            {
                return (T) res;
            }

            return AddComponent<T>();
        }

        /// <summary>按实例移除。用实例的运行时类型 + 自记 name 精确定位轨道，避免基类静态类型查错层。</summary>
        public void RemoveComponent<T>(T t) where T : Component
        {
            if (t == null) return;
            RemoveComponent(t.GetType(), t.Name ?? string.Empty);
        }

        /// <summary>按实例移除（Component.Dispose 内部用，静态类型是基类 Component）。</summary>
        public void RemoveComponent(Component comp)
        {
            if (comp == null) return;
            RemoveComponent(comp.GetType(), comp.Name ?? string.Empty);
        }

        public void RemoveComponent<T>() where T : Component
        {
            RemoveComponent(TypeInfo<T>.Type, string.Empty);
        }

        public void RemoveComponent<T>(string name) where T : Component
        {
            RemoveComponent(TypeInfo<T>.Type, name);
        }

        public void RemoveComponent(Type type)
        {
            RemoveComponent(type, string.Empty);
        }

        /// <summary>按 (type, name) 移除。name 空→单例轨道；非空→多例轨道。</summary>
        public void RemoveComponent(Type type, string name)
        {
            if (IsDispose) return;

            if (string.IsNullOrEmpty(name))
            {
                if (Components.TryGetValue(type, out var res))
                {
                    if (BaseType.TryGetValue(res, out var baseType))
                    {
                        Components.Remove(baseType.BaseType);
                        BaseType.Remove(res);
                    }
                    Components.Remove(type);
                    res.Dispose();
                }
            }
            else
            {
                if (NamedComponents != null && NamedComponents.TryGetValue(type, name, out var res))
                {
                    if (BaseType.TryGetValue(res, out var baseType))
                    {
                        NamedComponents.Remove(baseType.BaseType, baseType.Name);
                        BaseType.Remove(res);
                    }
                    NamedComponents.Remove(type, name);
                    res.Dispose();
                }
            }
        }

        public void AddOtherComponent<T>(T t) where T : Component
        {
            if (IsDispose || t == null) return;
            OtherComponents[t.GetType()] = t;
        }
        
        public void RemoveOtherComponent<T>(T t) where T : Component
        {
            if (IsDispose || t == null) return;
            if (OtherComponents.TryGetValue(t.GetType(), out var res) && res == t)
            {
                OtherComponents.Remove(t.GetType());
            }
        }

        #endregion

        public void DelayDispose(long delay)
        {
            if (delayDestroyTimerId != 0) GameTimerManager.Instance.Remove(ref delayDestroyTimerId);
            delayDestroyTimerId = GameTimerManager.Instance.NewOnceTimer(GameTimerManager.Instance.GetTimeNow() + delay,
                TimerType.DelayDestroyEntity, this);
        }
    }
}