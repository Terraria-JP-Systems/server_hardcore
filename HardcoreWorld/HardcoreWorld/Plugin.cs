using System;
using Terraria;
using TerrariaApi.Server;
using TShockAPI;

namespace HardcoreWorld
{
    /// <summary>
    /// ハードコア専用サーバー用プラグイン。
    ///
    /// ハードコアキャラが死亡したら全員をキックし、同じ設定（サイズ・難易度・evil・
    /// 特殊シード）でシードだけを変えた新しいワールドをその場で生成する。
    /// SSC を全消去するので、再接続したプレイヤーは新しいキャラクターで始まる。
    /// </summary>
    [ApiVersion(2, 1)]
    public class Plugin : TerrariaPlugin
    {
        public const string PluginName = "HardcoreWorld";

        private const string AdminPermission = "hardcoreworld.admin";
        private const string BypassPermission = "hardcoreworld.bypass";
        private const string CommandName = "hardcoreworld";

        private enum RotationPhase
        {
            Idle,
            Countdown,
            Draining,
            Generating
        }

        private PluginConfig _config;
        private PluginState _state;
        private WorldRotationService _rotation;
        private Command _command;

        private RotationPhase _phase = RotationPhase.Idle;
        private DateTime _countdownEndsUtc;
        private DateTime _drainDeadlineUtc;
        private string _rotationReason;
        private string _rotationActor;

        public override string Name => PluginName;
        public override string Author => "rimur";
        public override string Description =>
            "ハードコア死亡時にワールドを再生成するプラグイン";
        public override Version Version => new Version(1, 0, 0);

        internal PluginConfig Config => _config;
        internal PluginState State => _state;

        public Plugin(Main game) : base(game)
        {
        }

        public override void Initialize()
        {
            _config = PluginConfig.Load();
            _config.Normalize();
            _state = PluginState.Load();
            _rotation = new WorldRotationService(this);

            if (_config.EnforceRecommendedSettings)
                ApplyRecommendedTShockSettings();

            GetDataHandlers.KillMe.Register(OnKillMe, HandlerPriority.High);
            GetDataHandlers.PlayerInfo.Register(OnPlayerInfo, HandlerPriority.High);
            ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);
            ServerApi.Hooks.ServerJoin.Register(this, OnServerJoin);

            // GameUpdate (Main.Update) はプレイヤーが 1 人以上いないと呼ばれない。
            // 全員キックした後も状態遷移を進めるため、アイドル時にも呼ばれる
            // OnTickForThirdPartySoftwareOnly にも登録する。
            Main.OnTickForThirdPartySoftwareOnly += OnIdleTick;

            _command = new Command(AdminPermission, OnCommand, CommandName)
            {
                HelpText =
                    $"/{CommandName} status | rotate [reason] | cancel | reload"
            };
            Commands.ChatCommands.Add(_command);

            ValidateSettings();

            TShock.Log.ConsoleInfo(
                $"[{PluginName}] Loaded. Config: {PluginConfig.FilePath}");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                GetDataHandlers.KillMe.UnRegister(OnKillMe);
                GetDataHandlers.PlayerInfo.UnRegister(OnPlayerInfo);
                ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);
                ServerApi.Hooks.ServerJoin.Deregister(this, OnServerJoin);
                Main.OnTickForThirdPartySoftwareOnly -= OnIdleTick;

                if (_command != null)
                {
                    Commands.ChatCommands.Remove(_command);
                    _command = null;
                }

                TShock.Log.ConsoleInfo($"[{PluginName}] Disposed.");
            }

            base.Dispose(disposing);
        }

        /// <summary>
        /// ハードコアの死亡を検知してワールド再生成を予約する。
        /// TShock の HardcoreOnly / KickOnHardcoreDeath と併用する。
        /// </summary>
        private void OnKillMe(object sender, GetDataHandlers.KillMeEventArgs args)
        {
            if (!_config.Enabled || _phase != RotationPhase.Idle)
                return;

            TSPlayer player = args.Player;
            if (player == null || player.TPlayer == null || !player.ConnectionAlive)
                return;

            // difficulty: 0 = softcore, 1 = mediumcore, 2 = hardcore
            if (player.TPlayer.difficulty != 2)
                return;

            if (player.HasPermission(BypassPermission))
            {
                LogInfo($"{player.Name} は {BypassPermission} を持つためワールド再生成をスキップします。");
                return;
            }

            LogInfo($"{player.Name} がハードコアで死亡しました。ワールド再生成を予約します。");

            // TShock 側のキックが無効な場合でも、死亡した本人は必ず切断する。
            if (_config.KickOnDeath && !TShock.Config.Settings.KickOnHardcoreDeath)
            {
                try
                {
                    player.Kick(_config.DeathKickMessage, true, true, null, false);
                }
                catch (Exception ex)
                {
                    LogError($"{player.Name} のキックに失敗しました: {ex.Message}");
                }
            }

            ScheduleRotation($"{player.Name} のハードコア死亡", player.Name, null);
        }

        /// <summary>
        /// TShock の HardcoreOnly が無効でも、非ハードコアの参加を拒否する。
        /// </summary>
        private void OnPlayerInfo(object sender, GetDataHandlers.PlayerInfoEventArgs args)
        {
            if (!_config.Enabled || !_config.RequireHardcore)
                return;

            if (args.Player == null || !args.Player.ConnectionAlive)
                return;

            if (args.Difficulty == 2)
                return;

            if (args.Player.HasPermission(BypassPermission))
                return;

            LogInfo($"{args.Player.Name} はハードコア以外 (difficulty={args.Difficulty}) のためキックします。");
            args.Player.Kick(_config.NonHardcoreKickMessage, true, true);
        }

        private void OnServerJoin(JoinEventArgs args)
        {
            if (!_config.Enabled)
                return;

            if (args.Who < 0 || args.Who >= TShock.Players.Length)
                return;

            TSPlayer player = TShock.Players[args.Who];
            if (player == null)
                return;

            // 再生成中・再接続待ちの間に来たプレイヤーは弾く。
            if (_phase != RotationPhase.Idle)
            {
                player.Kick(_config.RotationKickMessage, true, true, null, false);
                return;
            }

            if (!string.IsNullOrWhiteSpace(_config.WelcomeMessage))
                player.SendInfoMessage(_config.WelcomeMessage);
        }

        private void OnGameUpdate(EventArgs args)
        {
            Tick();
        }

        /// <summary>
        /// プレイヤーが 0 人でも呼ばれるティック。キック後の状態遷移を進める。
        /// </summary>
        private void OnIdleTick()
        {
            Tick();
        }

        private void Tick()
        {
            if (!_config.Enabled)
                return;

            switch (_phase)
            {
                case RotationPhase.Countdown:
                    if (DateTime.UtcNow < _countdownEndsUtc)
                        return;

                    StartDrain();
                    break;

                case RotationPhase.Draining:
                    bool anyConnected = AnyPlayerConnected();
                    if (anyConnected && DateTime.UtcNow < _drainDeadlineUtc)
                        return;

                    if (anyConnected)
                        LogInfo("切断待ちがタイムアウトしました。残りの接続を無視して再生成します。");

                    FinishRotation();
                    break;
            }
        }

        /// <summary>
        /// 再生成を予約する。既に予約済みなら何もしない。
        /// </summary>
        private void ScheduleRotation(string reason, string actor, int? delaySeconds)
        {
            if (!_config.Enabled)
                return;

            if (_phase != RotationPhase.Idle)
                return;

            _rotationReason = reason;
            _rotationActor = actor;

            int delay = delaySeconds ?? _config.RotationDelaySeconds;
            if (delay < 0)
                delay = 0;

            _countdownEndsUtc = DateTime.UtcNow.AddSeconds(delay);
            _phase = RotationPhase.Countdown;

            if (_config.AnnounceRotation)
            {
                TShock.Utils.Broadcast(
                    $"ワールドを再生成します。{delay} 秒後に全員切断します。",
                    255, 165, 0);
            }
        }

        /// <summary>
        /// 全員をキックし、切断処理と SSC 保存が終わるのを待つフェーズへ移る。
        /// </summary>
        private void StartDrain()
        {
            _phase = RotationPhase.Draining;
            _drainDeadlineUtc = DateTime.UtcNow.AddSeconds(_config.DrainTimeoutSeconds);

            TShock.Utils.Broadcast(_config.RotationKickMessage, 255, 80, 80);

            var players = TShock.Players;
            if (players == null)
                return;

            foreach (TSPlayer player in players)
            {
                if (player == null || !player.ConnectionAlive)
                    continue;

                try
                {
                    // SSC は切断処理の中で保存される。ここでは保存しない。
                    player.Kick(_config.RotationKickMessage, true, true, null, false);
                }
                catch (Exception ex)
                {
                    LogError($"{player.Name} のキックに失敗しました: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 接続が空になったらワールドを再生成する。
        /// </summary>
        private void FinishRotation()
        {
            _phase = RotationPhase.Generating;

            try
            {
                bool success = _rotation.Rotate(_rotationReason, _rotationActor);
                if (success)
                {
                    LogInfo("ワールドを再生成しました。再接続すると新しいワールドに入れます。");
                }
                else
                {
                    LogError("ワールドの再生成に失敗しました。サーバーのログを確認してください。");
                }
            }
            catch (Exception ex)
            {
                LogError($"ワールド再生成中に致命的なエラーが発生しました: {ex}");
            }
            finally
            {
                _rotationReason = null;
                _rotationActor = null;
                _phase = RotationPhase.Idle;
            }
        }

        private bool AnyPlayerConnected()
        {
            var players = TShock.Players;
            if (players == null)
                return false;

            foreach (TSPlayer player in players)
            {
                if (player != null && player.ConnectionAlive)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// このサーバーの前提設定をメモリ上で強制する。
        /// TShock の設定ファイル自体は書き換えない。
        /// </summary>
        private void ApplyRecommendedTShockSettings()
        {
            var settings = TShock.Config.Settings;
            settings.HardcoreOnly = true;
            settings.MediumcoreOnly = false;
            settings.SoftcoreOnly = false;
            settings.KickOnHardcoreDeath = true;
            settings.BanOnHardcoreDeath = false;
            settings.RequireLogin = true;

            if (!string.IsNullOrWhiteSpace(_config.DeathKickMessage))
                settings.HardcoreKickReason = _config.DeathKickMessage;

            TShock.ServerSideCharacterConfig.Settings.Enabled = true;
            Main.ServerSideCharacter = true;

            LogInfo("TShock の推奨設定を適用しました (HardcoreOnly / SSC / RequireLogin)。");
        }

        private void ValidateSettings()
        {
            if (!TShock.Config.Settings.HardcoreOnly)
            {
                LogWarn(
                    "TShock の HardcoreOnly が無効です。プラグイン側の参加チェックは動作しますが、" +
                    "TShock の設定も有効にすることを推奨します。");
            }

            if (!Main.ServerSideCharacter)
            {
                LogWarn(
                    "SSC (ServerSideCharacter) が無効です。アイテムの持ち越しを防ぐには SSC が必要です。");
            }

            if (!TShock.Config.Settings.RequireLogin)
            {
                LogWarn(
                    "RequireLogin が無効です。SSC を全プレイヤーに適用するにはログインを必須にしてください。");
            }

            if (TShock.Config.Settings.BanOnHardcoreDeath)
            {
                LogWarn(
                    "BanOnHardcoreDeath が有効です。ハードコア死亡で BAN されると再接続できません。");
            }
        }

        private void OnCommand(CommandArgs args)
        {
            string sub = args.Parameters.Count > 0
                ? args.Parameters[0].ToLowerInvariant()
                : "status";

            switch (sub)
            {
                case "status":
                    ShowStatus(args);
                    break;

                case "rotate":
                    ForceRotate(args);
                    break;

                case "cancel":
                    CancelRotation(args);
                    break;

                case "reload":
                    _config = PluginConfig.Load();
                    _config.Normalize();

                    if (_config.EnforceRecommendedSettings)
                        ApplyRecommendedTShockSettings();

                    ValidateSettings();
                    args.Player.SendSuccessMessage($"[{PluginName}] 設定を再読み込みしました。");
                    break;

                default:
                    args.Player.SendInfoMessage(
                        $"使用方法: /{CommandName} status | rotate [reason] | cancel | reload");
                    break;
            }
        }

        private void ShowStatus(CommandArgs args)
        {
            var player = args.Player;
            player.SendInfoMessage($"[{PluginName}] Enabled={_config.Enabled}, Phase={_phase}");
            player.SendInfoMessage(
                $"World: \"{Main.worldName}\", id={Main.worldID}, " +
                $"size={Main.maxTilesX}x{Main.maxTilesY}, mode={Main.GameMode}");
            player.SendInfoMessage(
                $"Seed: {Main.ActiveWorldFileData?.SeedText}, Path: {Main.worldPathName}");
            player.SendInfoMessage(
                $"SSC: Main={Main.ServerSideCharacter}, " +
                $"Config={TShock.ServerSideCharacterConfig.Settings.Enabled}, " +
                $"HardcoreOnly={TShock.Config.Settings.HardcoreOnly}");
            player.SendInfoMessage(
                $"Runs={_state.RunNumber}, LastRotation={_state.LastRotationUtc ?? "(none)"}");
        }

        private void ForceRotate(CommandArgs args)
        {
            if (_phase != RotationPhase.Idle)
            {
                args.Player.SendErrorMessage(
                    $"[{PluginName}] 既にワールド再生成が進行中です ({_phase})。");
                return;
            }

            string reason = args.Parameters.Count > 1
                ? string.Join(" ", args.Parameters.GetRange(1, args.Parameters.Count - 1))
                : "手動実行";

            string actor = args.Player?.Name ?? "console";
            ScheduleRotation(reason, actor, 0);
            args.Player.SendSuccessMessage(
                $"[{PluginName}] ワールド再生成を開始します。理由: {reason}");
        }

        private void CancelRotation(CommandArgs args)
        {
            if (_phase == RotationPhase.Countdown)
            {
                _phase = RotationPhase.Idle;
                _rotationReason = null;
                _rotationActor = null;
                args.Player.SendSuccessMessage(
                    $"[{PluginName}] 予約されたワールド再生成をキャンセルしました。");
                return;
            }

            if (_phase == RotationPhase.Idle)
            {
                args.Player.SendInfoMessage(
                    $"[{PluginName}] キャンセルできる再生成はありません。");
                return;
            }

            args.Player.SendErrorMessage(
                $"[{PluginName}] キック後の再生成はキャンセルできません ({_phase})。");
        }

        private void LogInfo(string message)
        {
            TShock.Log.ConsoleInfo($"[{PluginName}] {message}");
        }

        private void LogWarn(string message)
        {
            TShock.Log.ConsoleWarn($"[{PluginName}] {message}");
        }

        private void LogError(string message)
        {
            TShock.Log.ConsoleError($"[{PluginName}] {message}");
        }
    }
}
