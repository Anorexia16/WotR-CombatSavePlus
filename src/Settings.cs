using UnityModManagerNet;

namespace CombatSavePlus
{
    public class Settings : UnityModManager.ModSettings
    {
        public bool AllowManualAndQuickSave = true;
        public bool AllowAutoSaveInCombat = false;
        public bool AllowIronManSaveInCombat = true;

        public bool PreserveEnemyFullState = true;

        public bool RestoreRtwpCooldowns = true;
        public bool RestoreRtwpActiveCommands = true;
        public bool AutoPauseOnRtwpLoad = true;

        public bool RestoreTurnBasedState = true;
        public bool SyncCombatModeOnLoad = true;

        public bool ShowLiveInspectorInGui = true;
        public bool VerboseLogging = false;

        public override void Save(UnityModManager.ModEntry modEntry)
        {
            Save(this, modEntry);
        }
    }
}
