using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Terraria;
using Terraria.IO;
using Terraria.Utilities;
using Terraria.WorldBuilding;
using TShockAPI;
using TShockAPI.DB;

namespace HardcoreWorld
{
    /// <summary>
    /// 現在のワールドを保存・アーカイブし、同じ設定（サイズ・難易度・evil・特殊シード）で
    /// シードだけを変えた新しいワールドをその場で生成する。
    ///
    /// TShock は同時に 1 ワールドしか持てないため、この処理はサーバー全体の
    /// ワールド切り替えになる。生成中はメインスレッドが止まる。
    /// 呼び出し前に全プレイヤーが切断されていることが前提。
    /// </summary>
    internal sealed class WorldRotationService
    {
        private readonly Plugin _plugin;

        public WorldRotationService(Plugin plugin)
        {
            _plugin = plugin;
        }

        /// <summary>生成処理中かどうか。</summary>
        public bool IsRotating { get; private set; }

        private PluginConfig Config => _plugin.Config;
        private PluginState State => _plugin.State;

        /// <summary>
        /// ワールドを再生成する。成功したら true。
        /// 失敗した場合は、可能なら元のワールドを復元する。
        /// </summary>
        public bool Rotate(string reason, string actorName)
        {
            if (IsRotating)
                return false;

            if (string.IsNullOrWhiteSpace(Main.worldPathName))
            {
                LogError("Main.worldPathName が空のためワールドを再生成できません。");
                return false;
            }

            IsRotating = true;
            var stopwatch = Stopwatch.StartNew();
            string worldPath = Path.GetFullPath(Main.worldPathName);
            string worldDir = Path.GetDirectoryName(worldPath);
            if (string.IsNullOrEmpty(worldDir))
                worldDir = AppContext.BaseDirectory;

            string backupPath = null;
            WorldSettings settings = null;
            bool generated = false;

            try
            {
                settings = CaptureSettings(worldPath);
                int nextRun = State.RunNumber + 1;
                string newName = FormatWorldName(settings.WorldName, nextRun);

                LogInfo(
                    $"ワールド再生成を開始します。理由: {reason}" +
                    (string.IsNullOrEmpty(actorName) ? string.Empty : $" / 実行者: {actorName}"));
                LogInfo(
                    $"元ワールド: {settings.WorldName} ({worldPath}) " +
                    $"size={settings.SizeX}x{settings.SizeY}, mode={settings.GameMode}, " +
                    $"evil={(settings.Crimson ? "crimson" : "corruption")}");

                // 古いワールドを最新の状態にしてから退避する。
                // 失敗しても、退避したファイルはそのまま使えるので続行する。
                try
                {
                    TShock.Utils.SaveWorld();
                }
                catch (Exception ex)
                {
                    LogError($"再生成前のワールド保存に失敗しました（続行します）: {ex.Message}");
                }

                backupPath = BackupOldWorld(worldPath, worldDir);

                // 元ワールドで有効だった特殊シードだけを引き継ぐ。
                ApplySpecialSeedOptions(settings);

                // WorldFile.LoadWorld の生成分岐と同じ下準備。
                if (Main.rand == null)
                    Main.rand = new UnifiedRandom(unchecked((int)DateTime.UtcNow.Ticks));
                Main.lockMenuBGChange = true;
                Main.checkXMas();
                Main.checkHalloween();

                Main.DefaultSeed = string.Empty;
                Main.AutogenSeedName = string.Empty;
                Main.autoGenFileLocation = worldPath;
                Main.worldName = newName;
                Main.GameMode = settings.GameMode;
                Main.maxTilesX = settings.SizeX;
                Main.maxTilesY = settings.SizeY;

                // 新しいワールドは朝から始める。
                Main.dayTime = true;
                Main.time = 0.0;

                // 0 = corruption, 1 = crimson。元ワールドの種類を固定する。
                WorldGen.WorldGenParam_Evil = settings.Crimson ? 1 : 0;

                var newData = WorldFile.CreateMetadata(newName, false, settings.GameMode);
                newData.SetWorldSize(settings.SizeX, settings.SizeY);
                newData.SetSeedToRandom();
                newData.HasCrimson = settings.Crimson;
                newData.GameMode = settings.GameMode;
                Main.ActiveWorldFileData = newData;

                LogInfo(
                    $"新ワールドを生成します: name=\"{newName}\", seed={newData.SeedText}, " +
                    $"size={settings.SizeX}x{settings.SizeY}, mode={settings.GameMode}, " +
                    $"evil={(settings.Crimson ? "crimson" : "corruption")}");

                // サーバー (netMode == 2) では clearWorld が sectionManager を作り直さない。
                // 稼働中のサーバーは gameMenu == false なので、生成中に
                // sectionManager へアクセスする処理が走る。null のままにしない。
                EnsureSectionManager();

                if (!WorldGen.GenerateWorld())
                    throw new InvalidOperationException("WorldGen.GenerateWorld() が false を返しました。");

                WorldFile.SaveNewWorld();
                generated = true;

                // ここから先は失敗してもワールド自体は有効なので、個別に処理する。
                SafeRun("リージョンの再読み込み", ReloadRegions);
                SafeRun("ワープの再読み込み", ReloadWarps);
                SafeRun("SSC の消去", ResetSscCharacters);

                State.RunNumber = nextRun;
                State.LastRotationUtc = DateTime.UtcNow.ToString("o");
                State.LastWorldPath = worldPath;
                State.LastSeed = Main.ActiveWorldFileData?.SeedText;
                State.Save();

                if (!Config.ArchiveOldWorld)
                    SafeRun("退避ファイルの削除", () => DeleteBackup(backupPath));

                stopwatch.Stop();
                LogInfo(
                    $"ワールド再生成が完了しました。{stopwatch.Elapsed.TotalSeconds:F1} 秒, " +
                    $"name=\"{Main.worldName}\", id={Main.worldID}, " +
                    $"seed={Main.ActiveWorldFileData?.SeedText}, path={worldPath}");

                return true;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                LogError($"ワールド再生成に失敗しました: {ex}");

                if (!generated)
                    TryRestoreOldWorld(worldPath, backupPath);

                return false;
            }
            finally
            {
                IsRotating = false;
            }
        }

        /// <summary>再接続待ちの間に参加してきたプレイヤーを弾くためのメッセージ。</summary>
        public string RotationKickMessage => Config.RotationKickMessage;

        private WorldSettings CaptureSettings(string worldPath)
        {
            var data = Main.ActiveWorldFileData;
            string name = Main.worldName;
            if (string.IsNullOrWhiteSpace(name))
                name = Path.GetFileNameWithoutExtension(worldPath);

            return new WorldSettings
            {
                WorldPath = worldPath,
                WorldName = name,
                SizeX = Main.maxTilesX,
                SizeY = Main.maxTilesY,
                GameMode = Main.GameMode,
                Crimson = data != null ? data.HasCrimson : WorldGen.crimson,
                Drunk = Main.drunkWorld,
                NotTheBees = Main.notTheBeesWorld,
                GetGood = Main.getGoodWorld,
                Anniversary = Main.tenthAnniversaryWorld,
                DontStarve = Main.dontStarveWorld,
                Remix = Main.remixWorld,
                NoTraps = Main.noTrapsWorld,
                Zenith = Main.zenithWorld,
                Skyblock = Main.skyblockWorld
            };
        }

        private void ApplySpecialSeedOptions(WorldSettings settings)
        {
            // 通常シードに戻してから、元ワールドで有効だった特殊シードだけを復元する。
            WorldGenerationOptions.Reset();

            if (!Config.PreserveSpecialSeedOptions)
                return;

            if (settings.Zenith)
            {
                // getfixedboi。依存オプションもまとめて有効になる。
                WorldGenerationOptions.Get<WorldSeedOption_Everything>().Enabled = true;
            }
            else
            {
                if (settings.Drunk)
                    WorldGenerationOptions.Get<WorldSeedOption_Drunk>().Enabled = true;
                if (settings.NotTheBees)
                    WorldGenerationOptions.Get<WorldSeedOption_NotTheBees>().Enabled = true;
                if (settings.GetGood)
                    WorldGenerationOptions.Get<WorldSeedOption_ForTheWorthy>().Enabled = true;
                if (settings.Anniversary)
                    WorldGenerationOptions.Get<WorldSeedOption_Anniversary>().Enabled = true;
                if (settings.DontStarve)
                    WorldGenerationOptions.Get<WorldSeedOption_DontStarve>().Enabled = true;
                if (settings.Remix)
                    WorldGenerationOptions.Get<WorldSeedOption_Remix>().Enabled = true;
                if (settings.NoTraps)
                    WorldGenerationOptions.Get<WorldSeedOption_NoTraps>().Enabled = true;
            }

            if (settings.Skyblock)
                WorldGenerationOptions.Get<WorldSeedOption_Skyblock>().Enabled = true;
        }

        private string FormatWorldName(string oldName, int runNumber)
        {
            string name = string.IsNullOrWhiteSpace(oldName) ? "Hardcore" : oldName;
            string formatted = Config.WorldNameFormat
                .Replace("{name}", name)
                .Replace("{run}", runNumber.ToString());

            return string.IsNullOrWhiteSpace(formatted) ? name : formatted;
        }

        /// <summary>
        /// 古いワールドとロールバック用 .bak を退避する。
        /// アーカイブが無効でも、生成に失敗したとき戻せるように一時ファイルとして残す。
        /// </summary>
        private string BackupOldWorld(string worldPath, string worldDir)
        {
            if (!File.Exists(worldPath))
            {
                LogError($"古いワールドファイルが見つかりません: {worldPath}");
                return null;
            }

            string archiveDir = worldDir;
            if (Config.ArchiveOldWorld)
            {
                archiveDir = Path.GetFullPath(Path.Combine(worldDir, Config.ArchiveFolderName));

                // ワールドと同じフォルダを指定されると、掃除で現行ワールドを消してしまう。
                if (string.Equals(archiveDir, Path.GetFullPath(worldDir), StringComparison.OrdinalIgnoreCase))
                {
                    LogError(
                        $"ArchiveFolderName がワールドと同じフォルダを指しています。" +
                        $"代わりに \"HardcoreArchive\" を使います。");
                    archiveDir = Path.Combine(worldDir, "HardcoreArchive");
                }

                Directory.CreateDirectory(archiveDir);
            }

            string baseName = Path.GetFileNameWithoutExtension(worldPath);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backupPath = MakeUniquePath(archiveDir, baseName, stamp);

            File.Move(worldPath, backupPath);

            // world.wld.bak / world.wld.bak1 ... も一緒に退避する。
            string fileName = Path.GetFileName(worldPath);
            foreach (string file in Directory.GetFiles(worldDir, fileName + ".bak*"))
            {
                if (Config.ArchiveOldWorld)
                {
                    string suffix = Path.GetFileName(file).Substring(fileName.Length);
                    string destination = backupPath + suffix;
                    try
                    {
                        File.Move(file, destination);
                    }
                    catch (Exception ex)
                    {
                        LogError($"{file} を退避できませんでした: {ex.Message}");
                    }
                }
                else
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch (Exception ex)
                    {
                        LogError($"{file} を削除できませんでした: {ex.Message}");
                    }
                }
            }

            if (Config.ArchiveOldWorld)
            {
                CleanupArchives(archiveDir, baseName);
                LogInfo($"古いワールドをアーカイブしました: {backupPath}");
            }

            return backupPath;
        }

        /// <summary>
        /// サーバーでは sectionManager が未初期化のことがある。
        /// ワールド生成中のコールバックが null 参照しないように用意する。
        /// </summary>
        private static void EnsureSectionManager()
        {
            int width = Math.Max(1, Main.maxTilesX / 200);
            int height = Math.Max(1, Main.maxTilesY / 150);

            if (Main.sectionManager == null ||
                Main.sectionManager.width != width ||
                Main.sectionManager.height != height)
            {
                Main.sectionManager = new WorldSections(width, height);
            }
        }

        private static string MakeUniquePath(string directory, string baseName, string stamp)
        {
            string path = Path.Combine(directory, $"{baseName}_{stamp}.wld");
            int suffix = 1;
            while (File.Exists(path))
            {
                path = Path.Combine(directory, $"{baseName}_{stamp}_{suffix++}.wld");
            }

            return path;
        }

        private void CleanupArchives(string archiveDir, string baseName)
        {
            if (Config.MaxArchivedWorlds <= 0)
                return;

            try
            {
                // このワールドのアーカイブだけを対象にする。
                var archives = Directory.GetFiles(archiveDir, baseName + "_*.wld")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ToList();

                for (int i = Config.MaxArchivedWorlds; i < archives.Count; i++)
                {
                    File.Delete(archives[i]);
                    foreach (string backup in Directory.GetFiles(
                        archiveDir, Path.GetFileName(archives[i]) + ".bak*"))
                    {
                        File.Delete(backup);
                    }
                }
            }
            catch (Exception ex)
            {
                LogError($"古いアーカイブの削除に失敗しました: {ex.Message}");
            }
        }

        private void DeleteBackup(string backupPath)
        {
            if (string.IsNullOrEmpty(backupPath))
                return;

            if (File.Exists(backupPath))
                File.Delete(backupPath);

            foreach (string backup in Directory.GetFiles(
                Path.GetDirectoryName(backupPath), Path.GetFileName(backupPath) + ".bak*"))
            {
                File.Delete(backup);
            }
        }

        private void ReloadRegions()
        {
            TShock.Regions?.Reload();
        }

        private void ReloadWarps()
        {
            TShock.Warps?.ReloadWarps();
        }

        private void ResetSscCharacters()
        {
            if (!Config.ResetAllSscOnRotation)
            {
                LogInfo("SSC の全消去は設定で無効です。死亡したプレイヤーの分だけ TShock が消去します。");
                return;
            }

            if (TShock.CharacterDB == null || TShock.UserAccounts == null)
            {
                LogError("SSC / アカウント管理が初期化されていないため、SSC を消去できません。");
                return;
            }

            List<UserAccount> accounts;
            try
            {
                accounts = TShock.UserAccounts.GetUserAccounts();
            }
            catch (Exception ex)
            {
                LogError($"アカウント一覧の取得に失敗しました: {ex.Message}");
                return;
            }

            int removed = 0;
            foreach (var account in accounts)
            {
                if (account == null)
                    continue;

                try
                {
                    if (TShock.CharacterDB.RemovePlayer(account.ID))
                        removed++;
                }
                catch (Exception ex)
                {
                    LogError($"{account.Name} の SSC 消去に失敗しました: {ex.Message}");
                }
            }

            LogInfo($"SSC キャラクターを消去しました: {removed}/{accounts.Count} アカウント。");
        }

        private void TryRestoreOldWorld(string worldPath, string backupPath)
        {
            if (string.IsNullOrEmpty(backupPath) || !File.Exists(backupPath))
            {
                LogError(
                    "元のワールドを復元できません。アーカイブが無効か、退避に失敗しています。");
                return;
            }

            try
            {
                File.Copy(backupPath, worldPath, true);

                var metadata = WorldFile.GetAllMetadata(worldPath, false);
                if (metadata != null)
                {
                    metadata.SetAsActive();
                    Main.worldName = metadata.Name;
                }

                WorldFile.LoadWorld();
                EnsureSectionManager();

                LogError("元のワールドを復元しました。");
            }
            catch (Exception ex)
            {
                LogError($"元のワールドの復元にも失敗しました: {ex}");
            }
        }

        private void SafeRun(string description, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LogError($"{description} に失敗しました: {ex.Message}");
            }
        }

        private void LogInfo(string message)
        {
            TShock.Log.ConsoleInfo($"[{Plugin.PluginName}] {message}");
        }

        private void LogError(string message)
        {
            TShock.Log.ConsoleError($"[{Plugin.PluginName}] {message}");
        }

        private sealed class WorldSettings
        {
            public string WorldPath;
            public string WorldName;
            public int SizeX;
            public int SizeY;
            public int GameMode;
            public bool Crimson;
            public bool Drunk;
            public bool NotTheBees;
            public bool GetGood;
            public bool Anniversary;
            public bool DontStarve;
            public bool Remix;
            public bool NoTraps;
            public bool Zenith;
            public bool Skyblock;
        }
    }
}
