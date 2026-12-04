using System.Collections.Generic;

namespace TaoTie
{
    public class AIManager:IManager,IUpdate
    {
        private const int CONST_VALUE_SKILL_CD_MIN_PRESERVE_TIME = 10;
        private Dictionary<long, AIComponent> unitIdUnits;
        private LinkedList<AIComponent> allAIUnit;
        private List<AIComponent> localAvatarAlertEnemies;
        private List<AIComponent> localAvatarAwareEnemies;
        private Actor localAvatar;
        private LocalInputController avatarInputController;
        /// <summary>
        /// [campId:[campId:Units]] campId（左）的敌对campId（右）
        /// </summary>
        public UnOrderDoubleKeyDictionary<uint, uint, List<Actor>> campIdCampIdEntityTable;
        /// <summary>
        /// [campId:Units]
        /// </summary>
        private UnOrderMultiMap<uint, Actor> campIdEntityTable;
        
        private Dictionary<string, long> publicCDs;
        #region IManager

        public void Init()
        {
            campIdEntityTable = new UnOrderMultiMap<uint, Actor>();
            campIdCampIdEntityTable = new UnOrderDoubleKeyDictionary<uint, uint, List<Actor>>();
            unitIdUnits = new Dictionary<long, AIComponent>();
            allAIUnit = new LinkedList<AIComponent>();
            localAvatarAlertEnemies = new List<AIComponent>();
            localAvatarAwareEnemies = new List<AIComponent>();
            publicCDs = new Dictionary<string, long>();
            
            Messager.Instance.AddListener<Actor>(0,MessageId.OnBeKill,Remove);
        }

        public void Destroy()
        {
            Messager.Instance.RemoveListener<Actor>(0,MessageId.OnBeKill,Remove);
            localAvatarAwareEnemies = null;
            localAvatarAlertEnemies = null;
            allAIUnit = null;
            unitIdUnits = null;
            campIdEntityTable = null;
            campIdCampIdEntityTable = null;
            publicCDs = null;
            avatarInputController = null;
            localAvatar = null;
        }

        public void Update()
        {
            for (var i = allAIUnit.First; i !=null; i=i.Next)
            {
                i.Value.Update();
            }
        }

        #endregion

        public void AddAI(AIComponent aiComponent)
        {
            unitIdUnits.Add(aiComponent.Id,aiComponent);
            allAIUnit.AddLast(aiComponent);
            var unit = aiComponent.GetParent<Actor>();
            campIdEntityTable.Add(unit.CampId,unit);
            RebuildEnemyTable();
        }
        
        public void RemoveAI(AIComponent aiComponent)
        {
            var unit = aiComponent.GetParent<Actor>();
            campIdEntityTable.Remove(unit.CampId,unit);
            localAvatarAwareEnemies.Remove(aiComponent);
            localAvatarAlertEnemies.Remove(aiComponent);
            allAIUnit.Remove(aiComponent);
            unitIdUnits.Remove(aiComponent.Id);
            RebuildEnemyTable();
        }
        
        private void Remove(Actor unit)
        {
            if (unit == null) return;
            if (unitIdUnits.TryGetValue(unit.Id, out var aiComponent))
            {
                localAvatarAwareEnemies.Remove(aiComponent);
                localAvatarAlertEnemies.Remove(aiComponent);
                allAIUnit.Remove(aiComponent);
                unitIdUnits.Remove(aiComponent.Id);
            }
            campIdEntityTable.Remove(unit.CampId,unit);
            RebuildEnemyTable();
        }

        /// <summary>
        /// 重建「我方阵营 -> 敌对阵营 -> 单位列表」交叉表。
        /// 旧实现只在某个阵营第一次出现时填充一次，之后依赖 UnOrderMultiMap 内部 List 的引用共享：
        /// SetLocalAvatar 会 Remove+Add 本地玩家，阵营列表被清空时整张 List 会被替换，
        /// 交叉表还指着旧 List；后创建的同阵营单位就永远进不了 GetEnemies 的结果，
        /// 表现就是「AI 感知不到、也不攻击这些单位」。增删单位后重建，感知仍走 AI 自己的 camp 表。
        /// </summary>
        private void RebuildEnemyTable()
        {
            campIdCampIdEntityTable.Clear();
            foreach (var mine in campIdEntityTable)
            {
                foreach (var other in campIdEntityTable)
                {
                    if (!AttackHelper.CheckIsEnemyCamp(mine.Key, other.Key)) continue;
                    campIdCampIdEntityTable.Add(mine.Key, other.Key, other.Value);
                }
            }
        }

        public bool CanUseSkill(string pCDName, Entity targetEntity)
        {
            if (publicCDs.TryGetValue(pCDName, out var time))
            {
                return GameTimerManager.Instance.GetTimeNow() > time;
            }
            return true;
        }

        public void SetSkillUsed(string pCDName)
        {
            if(!string.IsNullOrEmpty(pCDName))
                publicCDs[pCDName] = GameTimerManager.Instance.GetTimeNow() + CONST_VALUE_SKILL_CD_MIN_PRESERVE_TIME;
        }

        public Dictionary<uint, List<Actor>> GetEnemies(uint campID)
        {
            if(campIdCampIdEntityTable.ContainsKey(campID))
                return campIdCampIdEntityTable[campID];
            return null;
        }

        /// <summary>
        /// 设置主控
        /// </summary>
        /// <param name="avatar"></param>
        public void SetLocalAvatar(Actor avatar)
        {
            if (localAvatar != null)
            {
                campIdEntityTable.Remove(localAvatar.CampId,localAvatar);
            }
            this.localAvatar = avatar;
            if (avatar != null)
            {
                avatarInputController = avatar.GetComponent<LocalInputController>();
                campIdEntityTable.Add(localAvatar.CampId,localAvatar);
            }
            else
            {
                avatarInputController = null;
            }
            RebuildEnemyTable();
        }

        public Unit GetUnit(long id)
        {
            if (id == localAvatar?.Id)
            {
                return localAvatar;
            }
            if (unitIdUnits.TryGetValue(id, out var res))
            {
                return res.GetParent<Unit>();
            }

            return null;
        }
    }
}