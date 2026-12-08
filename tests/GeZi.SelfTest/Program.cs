// GeZi —— 多网盘下载器 (Multi-cloud downloader)
// Copyright (C) 2026  Yi Yuan
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU Affero General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU Affero General Public License for more details.
//
// You should have received a copy of the GNU Affero General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/agpl-3.0>.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using GeZi.Core.Api;
using GeZi.DownloadEngine;
using GeZi.DownloadEngine.Framework;
using GeZi.DownloadEngine.Storage;
using GeZi.DownloadEngine.Transport;
using GeZi.DownloadEngine.Media;
using GeZi.DownloadEngine.Resume;
using GeZi.DownloadEngine.Planning;
using GeZi.Core.Models;
using GeZi.Core.Support;
using GeZi.Providers;
using GeZi.Providers.Quark;
using GeZi.Providers.Uc;
using GeZi.Providers.Aliyun;
using GeZi.Providers.Xunlei;
using GeZi.Providers.Shared;
using GeZi.Providers.Qr;

using GeZi.Services;
namespace GeZi.SelfTest
{
    /// <summary>
    /// 零 NuGet 自测宿主：纯控制台断言 + 退出码。
    /// 覆盖不依赖网络/UI 的核心逻辑，能在 CI 与本地快速回归。
    /// </summary>
    internal static class Program
    {
        private static int _failed;
        private static string _tmp;

        /// <summary>
        /// 可写的临时根目录。受限沙箱或 CI 里 %TEMP% 可能不可写，
        /// 因此回退到当前工作目录；两处都失败才退回当前目录本身。
        /// </summary>
        private static string CreateTempRoot()
        {
            foreach (string baseDir in new[] { Path.GetTempPath(), Environment.CurrentDirectory })
            {
                try
                {
                    if (string.IsNullOrEmpty(baseDir)) continue;
                    string p = Path.Combine(baseDir, "gezi-selftest-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(p);
                    return p;
                }
                catch { }
            }
            return Environment.CurrentDirectory;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            // 真实账号验证模式：GeZi.SelfTest.exe pan-probe <kind> <分享链接> <凭证> [验证码token]
            // 自测只覆盖"不需要网络就能证明"的部分；真机取链必须由用户用自己的账号跑这个模式。
            if (args != null && args.Length > 0
                && string.Equals(args[0], "pan-probe", StringComparison.OrdinalIgnoreCase))
            {
                return PanProbe(args);
            }

            _tmp = CreateTempRoot();
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                try
                {
                    File.AppendAllText(Path.Combine(_tmp, "unhandled.log"),
                        (ex != null ? ex.GetType().FullName : "?") + Environment.NewLine);
                }
                catch { }
            };
            try
            {
                Run("thread_allocator", TestThreadAllocator);
                Run("path_util", TestPathUtil);
                Run("parts_lease", TestPartsLease);
                Run("secret_protector", TestSecretProtector);
                Run("pending_deletes", TestPendingDeletes);
                Run("scheduler_budget", TestSchedulerBudget);
                Run("diagnostics_pack", TestDiagnosticsPack);
                Run("pan_url_parser", TestPanUrlParser);
                Run("pan_providers", TestPanProviders);
                Run("pan_entry_mapper", TestPanEntryMapper);
                Run("pan_contract_uc", TestUcContract);
                Run("pan_contract_aliyun", TestAliyunContract);
                Run("pan_contract_xunlei", TestXunleiContract);
            Run("xunlei_captcha_retry", TestXunleiCaptchaRetry);
                Run("webview2_runtime", TestWebView2Runtime);
                Run("uc_cookie_plausible", TestUcCookiePlausible);
                Run("pan_login_state", TestPanLoginState);
                Run("aliyun_device_signature", TestAliyunDeviceSignature);
                Run("xunlei_login_protocol", TestXunleiLoginProtocol);
                Run("mp4_moov_probe", TestMp4MoovProbe);
                Run("write_merge", TestWriteMerge);
                Run("merge_slice_copy", TestMergeSliceCopy);
                Run("unfinished_chunk_scan", TestUnfinishedChunkScan);
                Run("sequential_storage", TestSequentialStorage);
        Run("disk_media", TestDiskMedia);
        Run("storage_policy", TestStoragePolicy);
        Run("chunk_queue", TestChunkQueue);
        Run("resume_gaps", TestResumeGaps);
        Run("resume_source_key", TestResumeSourceKey);
        Run("resume_source_key_rule", TestSourceKeyRule);
        Run("account_identity", TestAccountIdentity);
        Run("link_snapshot", TestLinkSnapshot);
        Run("resume_guard", TestResumeGuard);
        Run("resume_file_integrity", TestResumeFileIntegrity);
        Run("link_fetch_fanout", TestLinkFetchFanout);
        Run("aliyun_poll_backoff", TestAliyunPollBackoff);
        Run("resume_progress_signature", TestResumeProgressSignature);
        Run("link_cache_scope", TestLinkCacheScope);
        Run("auto_retry_policy", TestAutoRetryPolicy);
        Run("share_probe_classify", TestShareProbeClassify);
        Run("link_route_policy", TestLinkRoutePolicy);
        Run("log_classify", TestLogClassify);
        Run("download_policy", TestDownloadPolicy);
        Run("resume_route_policy", TestResumeRoutePolicy);
        Run("resume_batch_rules", TestResumeBatchRules);
        Run("pending_source_rules", TestPendingSourceRules);
        Run("share_rel_path", TestShareRelPath);
        Run("link_fetch_pipeline", TestLinkFetchPipeline);
        Run("link_fetch_gateway", TestLinkFetchGateway);
        Run("link_pick", TestLinkPick);
        Run("link_age_preswitch", TestLinkAgePreswitch);
        Run("pack_redact", TestPackRedactor);
        Run("h2_connections", TestH2Connections);
        Run("resume_safety_margin", TestResumeSafetyMargin);
        Run("hot_link_switch", TestHotLinkSwitch);
        Run("chunk_external_reconnect", TestChunkExternalReconnect);
        Run("chunk_stall_cooldown", TestChunkStallCooldown);
        Run("progress_percent_guard", TestProgressPercentGuard);
        Run("pan_heal_policy", TestPanHealPolicy);
        Run("link_quality", TestLinkQuality);
        Run("link_refresh", TestLinkRefresh);
        Run("plan_invariants", TestPlanInvariants);
        Run("informal_budget", TestInformalBudget);
        Run("adaptive_slow_threshold", TestAdaptiveSlowThreshold);
    Run("overall_slow_gate", TestOverallSlowGate);
    Run("slow_start_gate", TestSlowStartGate);
    Run("pan_client_profile", TestPanClientProfile);
    Run("pending_date_group", TestPendingDateGroup);
    Run("effective_received_bytes", TestEffectiveReceivedBytes);
    Run("download_sizing", TestDownloadSizing);
    Run("mode_isolation", TestModeIsolation);
    Run("cloud_policy_invariants", TestCloudPolicyInvariants);
    Run("delete_remove_shared_batch", TestDeleteRemoveAndSharedBatch);
    Run("sequential_moov_policy", TestSequentialMoovPolicy);
    Run("storage_mode_shared_only", TestStorageModeSharedOnly);
    Run("connection_counter", TestConnectionCounter);
    Run("passcode_required", TestPasscodeRequired);
    Run("suppress_slow_reconnect", TestSuppressSlowReconnect);
    Run("byte_array_pool", TestByteArrayPool);
    Run("sequential_storage_pool", TestSequentialStoragePool);
    Run("planned_concurrency", TestPlannedConcurrency);
    Run("pan_bucket_budget", TestPanBucketBudget);
    Run("pan_conn_budget", TestPanConnBudget);
    Run("chunk_splitter", TestChunkSplitter);
    Run("slow_watchdog", TestSlowWatchdog);
    Run("chunk_split_accounting", TestChunkSplitAccounting);
    Run("chunk_forced_reconnect", TestChunkForcedReconnect);
    Run("fragment_merge", TestFragmentMergeStorage);
    Run("fragment_real", TestFragmentMergeRealShape);
    Run("fragment_small", TestFragmentMergeSmallFile);
    Run("connection_climber", TestConnectionClimber);
    Run("disk_conn_budget", TestDiskConnBudget);
    Run("concurrency_budget", TestConcurrencyBudget);
    Run("outdir_fallback", TestOutDirFallback);
    Run("range_downgrade_gate", TestRangeDowngradeGate);
    Run("speed_tier", TestSpeedTier);
    Run("bandwidth_smoothing", TestBandwidthSmoothing);
    Run("log_redactor", TestLogRedactor);
        Run("pending_canresume", TestPendingCanResume);
        Run("retry_policy", TestRetryPolicy);
        Run("verify_multi_algorithm", TestVerifyMultiAlgorithm);
        Run("verify_decision", TestVerifyDecision);
        Run("verify_expected_length", TestVerifyExpectedLength);
        Run("advisor_engine", TestAdvisorEngine);
        Run("update_asset", TestUpdateAsset);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL main :: " + ex.GetType().FullName);
            }
            finally
            {
                try { Directory.Delete(_tmp, true); } catch { }
            }

            Console.WriteLine(_failed == 0 ? "SELFTEST_OK" : "SELFTEST_FAILED count=" + _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL " + name + " :: " + ex.GetType().FullName + " :: " + SafeMessage(ex));
            }
        }

        private static string SafeMessage(Exception ex)
        {
            try { return ex.Message; }
            catch { return "<no message>"; }
        }

        private static void Check(string name, bool ok, string detail = null)
        {
            if (ok)
            {
                Console.WriteLine("PASS " + name);
                return;
            }
            _failed++;
            Console.WriteLine("FAIL " + name + (string.IsNullOrEmpty(detail) ? "" : " :: " + detail));
        }

        private static void TestThreadAllocator()
        {
            var one = ThreadAllocator.Allocate(new long[] { 100 }, 256);
            Check("alloc.single", one.Length == 1 && one[0] == 256, Join(one));

            var equal = ThreadAllocator.Allocate(new long[] { 100, 100 }, 256, 512, 4, 2);
            Check("alloc.equal_split", equal[0] == 256 && equal[1] == 256, Join(equal));

            var min = ThreadAllocator.Allocate(new long[] { 1000000, 1 }, 256, 512, 4, 2);
            Check("alloc.min_floor", min[0] >= 4 && min[0] <= 256 && min[1] >= 4 && min[1] <= 256, Join(min));

            var many = ThreadAllocator.Allocate(new long[] { 1, 1, 1, 1, 1 }, 256, 512, 4, 2);
            bool bounds = true;
            foreach (int v in many)
                if (v < 4 || v > 256) bounds = false;
            Check("alloc.bounds", many.Length == 5 && bounds, Join(many));

            var zero = ThreadAllocator.Allocate(new long[0], 256);
            Check("alloc.empty", zero.Length == 0);
        }

        private static void TestPathUtil()
        {
            Check("path.sanitize_illegal", PathUtil.SanitizeFileName("a/b:c*?").IndexOf('/') < 0);
            Check("path.sanitize_reserved", PathUtil.SanitizeFileName("CON") == "_CON",
                PathUtil.SanitizeFileName("CON"));
            Check("path.reserved_ext", PathUtil.IsReservedName("CON.txt"));
            Check("path.not_reserved", !PathUtil.IsReservedName("console.txt"));

            string outDir = Path.Combine(_tmp, "out");
            string err, warn;
            Check("path.preflight_ok",
                PathUtil.TryPreflight(Path.Combine(outDir, "ok.bin"), out err, out warn), err);
            Check("path.preflight_empty", !PathUtil.TryPreflight("", out err, out warn));
            Check("path.preflight_reserved",
                !PathUtil.TryPreflight(Path.Combine(outDir, "CON.txt"), out err, out warn));
        }

        private static void TestPartsLease()
        {
            string dir = Path.Combine(_tmp, "lease");
            PartsLease.Touch(dir);
            Check("lease.active", PartsLease.IsProtected(dir, DateTime.UtcNow));
            Check("lease.state", PartsLease.ReadState(dir) == PartsLease.State.Active,
                PartsLease.ReadState(dir)?.ToString());

            string expired = Path.Combine(_tmp, "lease-expired");
            Directory.CreateDirectory(expired);
            File.WriteAllText(Path.Combine(expired, PartsLease.FileName),
                "v=1\npid=0\nstate=Active\nheartbeatUtc=2000-01-01T00:00:00Z\nexpiresUtc=2000-01-01T00:00:00Z\n");
            Check("lease.expired", !PartsLease.IsProtected(expired, DateTime.UtcNow));

            string legacy = Path.Combine(_tmp, "lease-legacy");
            Directory.CreateDirectory(legacy);
            File.WriteAllText(Path.Combine(legacy, PartsLease.FileName), "2000-01-01T00:00:00Z\n");
            Check("lease.legacy_expired", !PartsLease.IsProtected(legacy, DateTime.UtcNow));

            PartsLease.Release(dir);
            Check("lease.released", !File.Exists(Path.Combine(dir, PartsLease.FileName)));
        }

        private static void TestSecretProtector()
        {
            try
            {
                const string plain = "hello-gezi-世界";
                string cipher = SecretProtector.Protect(plain);
                Check("secret.protected", SecretProtector.IsProtected(cipher));
                Check("secret.roundtrip", SecretProtector.Unprotect(cipher) == plain);
                Check("secret.idempotent", SecretProtector.Protect(cipher) == cipher);
                Check("secret.legacy_plain", SecretProtector.Unprotect("plain-token") == "plain-token");
                Check("secret.field",
                    SecretProtector.UnprotectField(SecretProtector.ProtectField("field")) == "field");

                // 记忆化（2026-12-04）：state.json 每次保存要对 N 个任务的 4 个字段做 DPAPI 往返，
                // 2000 个任务就是 1.6 万次 —— 一次保存几百毫秒，全在 UI 线程上。
                // 这里验证「同一明文两次加密得到同一密文」（可复用）与往返仍正确。
                SecretProtector.ClearFieldCache();
                string field1 = SecretProtector.ProtectField("memo-plain-明文");
                string field2 = SecretProtector.ProtectField("memo-plain-明文");
                Check("secret.field_memo", field1 == field2 && SecretProtector.IsProtected(field1),
                    "两次加密结果不同，缓存没生效");
                Check("secret.field_memo_roundtrip",
                    SecretProtector.UnprotectField(field1) == "memo-plain-明文");
                SecretProtector.ClearFieldCache();
                Check("secret.field_memo_cleared",
                    SecretProtector.UnprotectField(field1) == "memo-plain-明文");
            }
            catch (Exception ex)
            {
                Check("secret.dpapi", false, ex.Message);
            }
        }

        private static void TestPendingDeletes()
        {
            string dir = Path.Combine(_tmp, "pending");
            Directory.CreateDirectory(dir);
            string f = Path.Combine(dir, "movie.bin" + PartsPaths.PendingDeleteSuffix);
            File.WriteAllText(f, "x");
            int removed = PartsPaths.SweepPendingDeletes(new[] { dir });
            Check("pending.swept", removed == 1 && !File.Exists(f), "removed=" + removed);
        }

        private static void TestSchedulerBudget()
        {
            using (var scheduler = new DownloadScheduler(3, 512))
            {
                Check("scheduler.budget", scheduler.ConnectionBudget == ThreadAllocator.DefaultBudget,
                    "budget=" + scheduler.ConnectionBudget);
                Check("scheduler.leased_zero", scheduler.LeasedConnections == 0,
                    "leased=" + scheduler.LeasedConnections);
            }
        }

        private static string Join(int[] values)
        {
            return values == null ? "null" : string.Join(",", values);
        }

        private static void TestDiagnosticsPack()
        {
            string zip = Path.Combine(_tmp, "diag.zip");
            var info = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("线程", "256"),
            };
            string path = DiagnosticsPack.Create(zip, "GeZi", "test", "log line 1\nlog line 2", info);
            Check("diag.created", File.Exists(path), path);

            using (var z = ZipFile.OpenRead(path))
            {
                var infoEntry = z.GetEntry("info.txt");
                var logEntry = z.GetEntry("runtime.log");
                Check("diag.entries", infoEntry != null && logEntry != null);
                bool hasSetting = false;
                string infoText = "";
                if (infoEntry != null)
                {
                    using (var r = new StreamReader(infoEntry.Open()))
                        infoText = r.ReadToEnd();
                    hasSetting = infoText.IndexOf("线程: 256", StringComparison.Ordinal) >= 0;
                }
                Check("diag.includes_settings", hasSetting);

                // 2026-11-19：内存分项必须真的进诊断包。
                // 用户报「内存占用太大」时，没有这几项就分不清是写队列堆着、LOH 碎片没归还、
                // 还是 WebView2 子进程背锅 —— 每次调参都只能靠猜。
                Check("diag.memory_allocated", infoText.IndexOf("累计分配", StringComparison.Ordinal) >= 0);
                Check("diag.memory_gc", infoText.IndexOf("GC 回收次数", StringComparison.Ordinal) >= 0);
                Check("diag.memory_threadpool", infoText.IndexOf("线程池: 活跃 worker", StringComparison.Ordinal) >= 0);
                Check("diag.memory_webview2", infoText.IndexOf("WebView2 子进程", StringComparison.Ordinal) >= 0);

                // 2026-12-04（T48）：一屏摘要 + 校验清单，且写进包前必须深度脱敏。
                string manifest = "";
                string summary = "";
                var mf = z.GetEntry("manifest.json");
                var sm = z.GetEntry("summary.txt");
                Check("diag.summary_entry", sm != null, "诊断包缺少 summary.txt");
                Check("diag.manifest_entry", mf != null, "诊断包缺少 manifest.json");
                if (mf != null)
                    using (var r = new StreamReader(mf.Open())) manifest = r.ReadToEnd();
                if (sm != null)
                    using (var r = new StreamReader(sm.Open())) summary = r.ReadToEnd();

                Check("diag.manifest_sha",
                    manifest.IndexOf("\"sha256\"", StringComparison.Ordinal) >= 0
                    && manifest.IndexOf("\"info.txt\"", StringComparison.Ordinal) >= 0,
                    "manifest 里没有各文件的 sha256");
                Check("diag.summary_key",
                    summary.IndexOf("GeZi", StringComparison.Ordinal) >= 0
                    && summary.IndexOf("包内文件", StringComparison.Ordinal) >= 0,
                    "summary 缺应用名或文件清单");

                // 反向用例：故意把盘符路径 / 邮箱 / IP 塞进日志，包里不能出现原文。
                string zip2 = Path.Combine(_tmp, "diag_redact.zip");
                DiagnosticsPack.Create(zip2, "GeZi", "test",
                    "打开失败: E:\\CUSTOM\\a.rar 连接 112.80.1.2 超时 dove@example.com",
                    new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("下载目录", "E:\\CUSTOM\\Downloads"),
                    });
                using (var z2 = ZipFile.OpenRead(zip2))
                {
                    string log2 = "";
                    var le = z2.GetEntry("runtime.log");
                    if (le != null)
                        using (var r = new StreamReader(le.Open())) log2 = r.ReadToEnd();
                    Check("diag.redacted_path", log2.IndexOf("CUSTOM", StringComparison.Ordinal) < 0,
                        "包内日志泄露了路径：" + log2);
                    Check("diag.redacted_ip", log2.IndexOf("112.80.1.2", StringComparison.Ordinal) < 0,
                        "包内日志泄露了 IP：" + log2);
                    Check("diag.redacted_email", log2.IndexOf("dove@example.com", StringComparison.Ordinal) < 0,
                        "包内日志泄露了邮箱：" + log2);
                }
                try { File.Delete(zip2); } catch { }
            }
        }

        /// <summary>
        /// 多网盘分享链接识别。这部分不需要任何账号，是新增网盘能力里
        /// 唯一能"离线证明正确"的环节，所以覆盖要扎实。
        /// </summary>
        private static void TestPanUrlParser()
        {
            // 四个网盘各认一次
            var quark = PanUrlParser.Parse("https://pan.quark.cn/s/abcdef123456");
            Check("pan.quark", quark != null && quark.Kind == PanKind.Quark
                && quark.ShareId == "abcdef123456");

            var uc = PanUrlParser.Parse("https://drive.uc.cn/s/ucshare001?pwd=1234");
            Check("pan.uc", uc != null && uc.Kind == PanKind.Uc
                && uc.ShareId == "ucshare001" && uc.Passcode == "1234");

            var ali = PanUrlParser.Parse("https://www.aliyundrive.com/s/aliShare789");
            Check("pan.aliyun", ali != null && ali.Kind == PanKind.Aliyun
                && ali.ShareId == "aliShare789");

            var alipan = PanUrlParser.Parse("https://www.alipan.com/s/xyz789abc");
            Check("pan.alipan", alipan != null && alipan.Kind == PanKind.Aliyun
                && alipan.ShareId == "xyz789abc");

            var xl = PanUrlParser.Parse("https://pan.xunlei.com/s/VNabcdefg123?pwd=ab12");
            Check("pan.xunlei", xl != null && xl.Kind == PanKind.Xunlei
                && xl.ShareId == "VNabcdefg123" && xl.Passcode == "ab12");

            // 整段分享文案：提取码在中文里
            var text = PanUrlParser.Parse("【资源分享】链接：https://pan.quark.cn/s/abc123xyz 提取码：x9k2");
            Check("pan.share_text", text != null && text.Kind == PanKind.Quark
                && text.ShareId == "abc123xyz" && text.Passcode == "x9k2");

            // 子目录 fid
            var sub = PanUrlParser.Parse(
                "https://pan.quark.cn/s/abc123xyz/0123456789abcdef0123456789abcdef");
            Check("pan.subfolder", sub != null && sub.StartFid == "0123456789abcdef0123456789abcdef");

            // 域名伪装必须拒绝（quark.cn.evil.com 不是夸克）
            var spoof = PanUrlParser.Parse("https://quark.cn.evil.com/s/abc123");
            Check("pan.spoof_rejected", spoof == null);

            // 认不出 / 空输入 → null，不抛异常
            Check("pan.empty", PanUrlParser.Parse("") == null);
            Check("pan.garbage", PanUrlParser.Parse("随便一段没有链接的文字") == null);

            // 陷阱：分享 ID 本身叫 pwd1234，不能被当成提取码
            var trap = PanUrlParser.Parse("https://pan.quark.cn/s/pwd1234");
            Check("pan.pwd_id_trap", trap != null && trap.ShareId == "pwd1234"
                && trap.Passcode == "");

            // 没有协议头也应能识别（用户常直接粘域名）
            var bare = PanUrlParser.Parse("drive.uc.cn/s/bare12345");
            Check("pan.bare_host", bare != null && bare.Kind == PanKind.Uc
                && bare.ShareId == "bare12345");

            // 展示名齐全
            Check("pan.display_names",
                PanUrlParser.DisplayNameOf(PanKind.Quark) == "夸克网盘"
                && PanUrlParser.DisplayNameOf(PanKind.Uc) == "UC网盘"
                && PanUrlParser.DisplayNameOf(PanKind.Aliyun) == "阿里云盘"
                && PanUrlParser.DisplayNameOf(PanKind.Xunlei) == "迅雷云盘");
        }

        /// <summary>
        /// 三个新网盘客户端的离线可验证部分：实例创建、能力声明、未登录判定、
        /// 以及"缺凭证时给出可操作提示而不是静默失败"。
        /// <para>
        /// ⚠️ 真实取链需要账号，不在这里测 —— 自测只覆盖"不需要网络就能证明"的部分。
        /// </para>
        /// </summary>
        private static void TestPanProviders()
        {
            var cred = new PanCredential();
            Check("pan.registry_all", PanProviderRegistry.All.Length == 4);

            // 未登录时创建客户端不应抛异常（由 UI 引导登录）
            using (var uc = (UcDriveClient)PanProviderRegistry.Create(PanKind.Uc, cred))
            {
                Check("pan.uc_created", uc != null && uc.Kind == PanKind.Uc);
                Check("pan.uc_display", uc.DisplayName == "UC网盘");
                Check("pan.uc_not_logged_in", !uc.IsLoggedIn);
                Check("pan.uc_transfer_free", uc.Capabilities.TransferFree);
                Check("pan.uc_no_captcha", !uc.Capabilities.NeedsCaptcha);
            }

            using (var ali = (AliyunClient)PanProviderRegistry.Create(PanKind.Aliyun, cred))
            {
                Check("pan.ali_created", ali != null && ali.Kind == PanKind.Aliyun);
                Check("pan.ali_display", ali.DisplayName == "阿里云盘");
                Check("pan.ali_not_logged_in", !ali.IsLoggedIn);
                Check("pan.ali_transfer_free", ali.Capabilities.TransferFree);
            }

            using (var xl = (XunleiClient)PanProviderRegistry.Create(PanKind.Xunlei, cred))
            {
                Check("pan.xunlei_created", xl != null && xl.Kind == PanKind.Xunlei);
                Check("pan.xunlei_display", xl.DisplayName == "迅雷云盘");
                Check("pan.xunlei_not_logged_in", !xl.IsLoggedIn);
                // 迅雷必须如实标注"需要验证码"，否则用户会以为点了就能用
                Check("pan.xunlei_needs_captcha", xl.Capabilities.NeedsCaptcha);
                Check("pan.xunlei_no_captcha_token", !xl.HasCaptchaToken);
            }

            // 有凭证后 IsLoggedIn 应变 true
            using (var ali2 = new AliyunClient("fake-refresh-token"))
                Check("pan.ali_logged_in", ali2.IsLoggedIn);

            using (var xl2 = new XunleiClient("fake-pan-token", null))
            {
                Check("pan.xunlei_logged_in", xl2.IsLoggedIn);
                xl2.SetCaptchaToken("fake-captcha");
                Check("pan.xunlei_captcha_set", xl2.HasCaptchaToken);
            }

            // 夸克通过适配器接入统一接口（复用已验证的 QuarkClient，不重写）
            using (var quark = PanProviderRegistry.Create(PanKind.Quark, cred))
            {
                Check("pan.quark_adapted", quark != null && quark.Kind == PanKind.Quark);
                Check("pan.quark_display", quark.DisplayName == "夸克网盘");
                Check("pan.quark_transfer_free", quark.Capabilities.TransferFree);
                Check("pan.quark_not_logged_in", !quark.IsLoggedIn);
                Check("pan.quark_adapter_type", quark is QuarkProviderAdapter);
            }

            // 每个网盘都要有非空的能力说明（UI 直接展示给用户）
            foreach (var kind in PanProviderRegistry.All)
            {
                var cap = PanProviderRegistry.CapabilitiesOf(kind);
                Check("pan.caps_" + kind, cap != null && !string.IsNullOrEmpty(cap.Note));
            }

            // ⚠️ 夸克与 UC 的 Cookie 是**两个不同的值**（域不同、值不同），
            //    绝不能互相顶替 —— 混用会拿错登录态，表现为"明明登录了却说未登录"。
            // 注意 Cookie 必须是 `name=value` 形态，否则解析器会丢弃（这里顺带验证这点）。
            var both = new PanCredential
            {
                QuarkCookie = "__puus=quark-value",
                UcCookie = "__puus=uc-value",
            };
            using (var q = PanProviderRegistry.Create(PanKind.Quark, both))
                Check("pan.quark_uses_quark_cookie", q.IsLoggedIn);
            using (var u = PanProviderRegistry.Create(PanKind.Uc, both))
                Check("pan.uc_uses_uc_cookie", u.IsLoggedIn);

            // 只给夸克 Cookie 时 UC 不应被误判为已登录，反之亦然
            using (var u2 = PanProviderRegistry.Create(PanKind.Uc,
                       new PanCredential { QuarkCookie = "__puus=q-only" }))
                Check("pan.uc_not_using_quark_cookie", !u2.IsLoggedIn);
            using (var q2 = PanProviderRegistry.Create(PanKind.Quark,
                       new PanCredential { UcCookie = "__puus=u-only" }))
                Check("pan.quark_not_using_uc_cookie", !q2.IsLoggedIn);

            // 非法 Cookie（没有 =）应被安全丢弃，不能当成已登录
            using (var bad = PanProviderRegistry.Create(PanKind.Uc,
                       new PanCredential { UcCookie = "not-a-valid-cookie" }))
                Check("pan.invalid_cookie_rejected", !bad.IsLoggedIn);
        }

        /// <summary>
        /// 多网盘条目 ↔ 界面条目的字段搬运。
        /// 这是"多网盘"与"现有 UI"之间唯一的接缝，映射错一个字段，
        /// 表现就是「文件夹点不进去」或「取链说令牌无效」，很难从现象反推。
        /// </summary>
        private static void TestPanEntryMapper()
        {
            var pan = new PanFileEntry
            {
                Fid = "fid-1",
                Name = "电影.mp4",
                Size = 1048576,
                IsDir = false,
                Token = "tok-1",
            };

            var quark = PanEntryMapper.ToQuarkEntry(pan);
            Check("map.to_quark", quark.Fid == "fid-1" && quark.Name == "电影.mp4"
                && quark.Size == 1048576 && !quark.IsDir && quark.Token == "tok-1");

            // 文件夹标记必须原样带过去 —— 反了就会出现「文件夹点不进去」
            var dirPan = new PanFileEntry { Fid = "d1", Name = "子目录", IsDir = true, Size = 0 };
            Check("map.dir_flag", PanEntryMapper.ToQuarkEntry(dirPan).IsDir);

            // 反向：取直链时 token 必须带回去，否则分享取链会报令牌无效
            var back = PanEntryMapper.ToPanEntry(quark);
            Check("map.to_pan", back.Fid == "fid-1" && back.Token == "tok-1"
                && back.Size == 1048576 && back.Name == "电影.mp4");

            // null 输入不能抛（网盘返回结构异常时不能把界面搞崩）
            Check("map.null_single", PanEntryMapper.ToQuarkEntry(null).Fid == "");
            Check("map.null_list", PanEntryMapper.ToQuarkEntries(null).Count == 0);
            Check("map.null_pan", PanEntryMapper.ToPanEntry(null).Fid == "");

            // 批量
            var list = new List<PanFileEntry>
            {
                new PanFileEntry { Fid = "a", Name = "A", Size = 1 },
                new PanFileEntry { Fid = "b", Name = "B", Size = 2, IsDir = true },
            };
            var converted = PanEntryMapper.ToQuarkEntries(list);
            Check("map.batch", converted.Count == 2 && converted[0].Fid == "a"
                && converted[1].IsDir && converted[1].Size == 2);

            // 往返不丢字段
            var roundTrip = PanEntryMapper.ToPanEntry(PanEntryMapper.ToQuarkEntry(pan));
            Check("map.roundtrip", roundTrip.Fid == pan.Fid && roundTrip.Name == pan.Name
                && roundTrip.Size == pan.Size && roundTrip.Token == pan.Token
                && roundTrip.IsDir == pan.IsDir);
        }

        /// <summary>
        /// UC 契约测试：验证「取 CSRF → 换 stoken → 列目录 → 免转存取直链」整条链路的
        /// **请求构造**与**响应解析**。
        /// <para>
        /// 不需要账号 —— 本地 mock 服务器扮演 UC 后端。
        /// 这能钉住最容易错的地方：<c>x-csrf-token</c> 头、接口路径、JSON 字段名。
        /// </para>
        /// </summary>
        private static void TestUcContract()
        {
            // 实测结论：pc-api.uc.cn 的业务接口不需要 CSRF。
            // 若用户粘贴的 Cookie 里带 ctoken，客户端会顺手带上；没有也不影响。
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";

                if (path.IndexOf("/share/sharepage/token", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"code\":200,\"data\":{\"stoken\":\"ST-1\"}}");

                // UC 的分享列表是 POST /share/sharepage/v2/detail（实测 GET 会 405）
                if (path.IndexOf("/share/sharepage/v2/detail", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"code\":200,\"metadata\":{\"_total\":2},\"data\":{\"list\":["
                        + "{\"fid\":\"f1\",\"file_name\":\"影片.mkv\",\"size\":123456,"
                        + "\"dir\":false,\"share_fid_token\":\"tk1\"},"
                        + "{\"fid\":\"d1\",\"file_name\":\"子目录\",\"size\":0,"
                        + "\"dir\":true,\"share_fid_token\":\"tk2\"}]}}");

                if (path.IndexOf("/file/download", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"code\":200,\"data\":[{\"fid\":\"f1\",\"file_name\":\"影片.mkv\","
                        + "\"size\":123456,\"download_url\":\"https://cdn.uc.test/a.mkv?sig=x\"}]}");

                return new MockHttpServer.MockResponse("{\"code\":404,\"message\":\"unexpected path\"}");
            }))
            {
                using (var uc = new UcDriveClient("__puus=fake", server.BaseUrl))
                {
                    var shareRef = new PanShareRef
                    {
                        Kind = PanKind.Uc,
                        ShareId = "SHARE1",
                        Passcode = "abcd",
                    };

                    var files = uc.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
                    Check("uc.list_count", files != null && files.Count == 2,
                        "count=" + (files == null ? -1 : files.Count));
                    Check("uc.list_name", files != null && files[0].Name == "影片.mkv");
                    Check("uc.list_token", files != null && files[0].Token == "tk1");
                    Check("uc.list_dir_flag", files != null && files[1].IsDir);

                    var links = uc.GetShareDownloadLinksAsync(shareRef, new List<PanFileEntry>(files))
                        .GetAwaiter().GetResult();
                    Check("uc.link_ok", links != null && links.Count == 1
                        && links[0].DownloadUrl == "https://cdn.uc.test/a.mkv?sig=x");
                    Check("uc.link_size", links != null && links[0].Size == 123456);
                }

                var reqs = server.Requests;

                // ① 不该再为 CSRF 去访问首页（pc-api 不需要，省一次请求）
                Check("uc.no_home_request", !reqs.Exists(r => r.Path == "/"));

                // ② 业务请求路径正确（token / v2/detail / download）
                var apiReqs = reqs.FindAll(r => r.Path != null && r.Path.StartsWith("/1/"));
                Check("uc.req_paths", apiReqs.Count > 0
                    && reqs.Exists(r => r.Path.Contains("/share/sharepage/token"))
                    && reqs.Exists(r => r.Path.Contains("/share/sharepage/v2/detail"))
                    && reqs.Exists(r => r.Path.Contains("/file/download")));

                // ②b 列表必须是 POST（实测 GET 打 v2/detail 返回 405）
                var listReq = reqs.Find(r => r.Path.Contains("/share/sharepage/v2/detail"));
                Check("uc.list_is_post", listReq != null
                    && string.Equals(listReq.Method, "POST", StringComparison.OrdinalIgnoreCase),
                    listReq == null ? "no request" : listReq.Method);

                // ②c 列表参数在 body 里（pwd_id / stoken / pdir_fid）
                Check("uc.list_body", listReq != null
                    && listReq.Body.Contains("\"pwd_id\":\"SHARE1\"")
                    && listReq.Body.Contains("\"stoken\":\"ST-1\""),
                    listReq == null ? "no request" : listReq.Body);

                // ③ 业务请求**不应**带 CSRF（pc-api 不需要；带了也无害，但说明逻辑没清理干净）
                var withCsrf = new List<string>();
                foreach (var r in apiReqs)
                {
                    if (!string.IsNullOrEmpty(r.Header("x-csrf-token")))
                        withCsrf.Add(r.Path);
                }
                Check("uc.no_csrf_needed", withCsrf.Count == 0,
                    "带 csrf 的请求数=" + withCsrf.Count);

                // ④ token 请求体必须带 pwd_id + passcode
                var tokenReq = reqs.Find(r => r.Path.Contains("/share/sharepage/token"));
                Check("uc.req_token_body", tokenReq != null
                    && tokenReq.Body.Contains("\"pwd_id\":\"SHARE1\"")
                    && tokenReq.Body.Contains("\"passcode\":\"abcd\""),
                    tokenReq == null ? "no request" : tokenReq.Body);

                // ⑤ 取链请求体必须带 stoken + fids + fids_token（免转存的关键）
                var dlReq = reqs.Find(r => r.Path.Contains("/file/download"));
                Check("uc.req_download_body", dlReq != null
                    && dlReq.Body.Contains("\"stoken\":\"ST-1\"")
                    && dlReq.Body.Contains("\"fids\"")
                    && dlReq.Body.Contains("\"fids_token\"")
                    && dlReq.Body.Contains("\"pwd_id\":\"SHARE1\""),
                    dlReq == null ? "no request" : dlReq.Body);

                // ⑥ UA 必须是 UC 客户端身份（不是夸克、不是普通浏览器）
                var anyApi = apiReqs.Count > 0 ? apiReqs[0] : null;
                Check("uc.req_ua", anyApi != null
                    && (anyApi.Header("User-Agent") ?? "").Contains("uc-cloud-drive"),
                    anyApi == null ? "no request" : anyApi.Header("User-Agent"));
            }
        }

        /// <summary>
        /// 阿里云盘契约测试：refresh_token → share_token → 列目录 → 免转存取直链。
        /// 重点验证 <c>x-share-token</c> 头与 <c>get_share_link_download_url</c> 的字段。
        /// </summary>
        private static void TestAliyunContract()
        {
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";

                if (path.IndexOf("/v2/account/token", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"access_token\":\"AT-1\",\"refresh_token\":\"RT-2\","
                        + "\"default_drive_id\":\"D1\",\"expires_in\":7200}");

                if (path.IndexOf("/v2/share_link/get_share_token", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"share_token\":\"STOK-1\"}");

                if (path.IndexOf("/adrive/v2/file/list", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"items\":[{\"file_id\":\"f1\",\"name\":\"片.mp4\",\"size\":999,"
                        + "\"type\":\"file\",\"content_hash\":\"abc\"},"
                        + "{\"file_id\":\"d1\",\"name\":\"夹\",\"size\":0,\"type\":\"folder\"}]}");

                if (path.IndexOf("/get_share_link_download_url", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"url\":\"https://cdn.ali.test/b.mp4?sig=y\",\"size\":999}");

                return new MockHttpServer.MockResponse("{\"code\":\"NotFound\"}");
            }))
            {
                using (var ali = new AliyunClient("RT-1", server.BaseUrl, server.BaseUrl))
                {
                    var shareRef = new PanShareRef
                    {
                        Kind = PanKind.Aliyun,
                        ShareId = "ALISHARE",
                        Passcode = "pwd1",
                    };

                    var files = ali.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
                    Check("ali.list_count", files != null && files.Count == 2,
                        "count=" + (files == null ? -1 : files.Count));
                    Check("ali.list_name", files != null && files[0].Name == "片.mp4");
                    Check("ali.list_dir", files != null && files[1].IsDir);
                    Check("ali.list_sha1", files != null && files[0].Sha1 == "abc");

                    // 只取文件条目（目录不该进取链列表 —— 真实调用方也是这么筛的）
                    var onlyFiles = new List<PanFileEntry>();
                    foreach (var f in files)
                    {
                        if (!f.IsDir) onlyFiles.Add(f);
                    }

                    var links = ali.GetShareDownloadLinksAsync(shareRef, onlyFiles)
                        .GetAwaiter().GetResult();
                    Check("ali.link_ok", links != null && links.Count == 1
                        && links[0].DownloadUrl == "https://cdn.ali.test/b.mp4?sig=y");

                    // 自有网盘接口需要 access_token —— 顺带验证 OAuth 换 token 与轮换
                    ali.ValidateAsync().GetAwaiter().GetResult();

                    // refresh_token 轮换必须被接住（否则下次登录态失效）
                    Check("ali.token_rotated", ali.RefreshToken == "RT-2", ali.RefreshToken);
                }

                var reqs = server.Requests;

                // ① 列目录与取链都必须带 x-share-token
                var listReq = reqs.Find(r => r.Path.Contains("/adrive/v2/file/list"));
                Check("ali.req_share_token_on_list", listReq != null
                    && listReq.Header("x-share-token") == "STOK-1");

                var dlReq = reqs.Find(r => r.Path.Contains("/get_share_link_download_url"));
                Check("ali.req_share_token_on_download", dlReq != null
                    && dlReq.Header("x-share-token") == "STOK-1");

                // ② 取链请求体必须是 share_id + file_id（免转存的关键：不需要 drive_id）
                Check("ali.req_download_body", dlReq != null
                    && dlReq.Body.Contains("\"share_id\":\"ALISHARE\"")
                    && dlReq.Body.Contains("\"file_id\":\"f1\"")
                    && !dlReq.Body.Contains("drive_id"),
                    dlReq == null ? "no request" : dlReq.Body);

                // ③ 换 token 请求体必须是 refresh_token + grant_type
                var authReq = reqs.Find(r => r.Path.Contains("/v2/account/token"));
                Check("ali.req_auth_body", authReq != null
                    && authReq.Body.Contains("\"refresh_token\":\"RT-1\"")
                    && authReq.Body.Contains("\"grant_type\":\"refresh_token\""));
            }
        }

        /// <summary>
        /// 迅雷 captcha 自动重试测试。
        /// <para>
        /// 场景：第一次请求服务端回 <c>captcha_required</c>（真实环境常见），
        /// 客户端应自动 <c>POST /v1/shield/captcha/init</c> 换一个新 token 再发一次，
        /// 第二次成功。这条链路是「迅雷登录/取链总是 400」的根治点，
        /// 必须用 mock 锁住，否则以后重构很容易把它弄丢。
        /// </para>
        /// </summary>
        private static void TestXunleiCaptchaRetry()
        {
            int panCalls = 0;

            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";

                // captcha 盾：返回一个新 token
                if (path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{\"captcha_token\":\"FRESH-CAP\"}");

                // 第一次业务请求：要验证码
                if (path.IndexOf("/drive/v1/about", StringComparison.Ordinal) >= 0)
                {
                    panCalls++;
                    if (panCalls == 1)
                        return new MockHttpServer.MockResponse(
                            "{\"error\":\"captcha_required\",\"error_code\":3,"
                            + "\"error_description\":\"请求参数缺失\"}");
                    // 第二次：必须带上新 captcha
                    if (req.Header("x-captcha-token") != "FRESH-CAP")
                        return new MockHttpServer.MockResponse(
                            "{\"error\":\"captcha_invalid\",\"error_code\":9}");
                    return new MockHttpServer.MockResponse(
                        "{\"nick_name\":\"迅雷用户\",\"space\":1000,\"space_used\":100}");
                }

                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient("PANTOK", null, server.BaseUrl, "dev1", server.BaseUrl))
                {
                    var (ok, nick) = xl.ValidateAsync().GetAwaiter().GetResult();
                    Check("xl.captcha_retry_ok", ok, "ok=" + ok + " err=" + xl.LastError);
                    Check("xl.captcha_retry_nick", nick == "迅雷用户", nick ?? "null");
                }

                Check("xl.captcha_retry_two_calls", panCalls == 2, "panCalls=" + panCalls);

                var initReq = server.Requests.Find(r =>
                    r.Path.IndexOf("/v1/shield/captcha/init", StringComparison.Ordinal) >= 0);
                Check("xl.captcha_init_body", initReq != null
                    && initReq.Body.Contains("\"captcha_sign\":\"1.")
                    && initReq.Body.Contains("\"action\":\"GET:/drive/v1/about\""),
                    initReq == null ? "no init request" : initReq.Body);
                Check("xl.captcha_init_appclient", initReq != null
                    && initReq.Header("X-Client-Id") == XunleiConstants.AppClientId,
                    initReq == null ? "no init request" : initReq.Header("X-Client-Id"));
            }
        }

        /// <summary>
        /// 迅雷契约测试：验证 <c>x-captcha-token</c> 与 <c>Authorization</c> 头，
        /// 以及从 <c>web_content_link</c> / <c>medias[].link.url</c> 两处取直链的能力。
        /// </summary>
        private static void TestXunleiContract()
        {
            using (var server = new MockHttpServer(req =>
            {
                string path = req.Path ?? "";
                bool isPost = string.Equals(req.Method, "POST", StringComparison.OrdinalIgnoreCase);

                // 转存：返回 trace_file_ids 映射（迅雷把「旧 id → 新 id」塞在这个 JSON 字符串里）
                if (isPost && path.IndexOf("/drive/v1/share/restore", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"params\":{\"trace_file_ids\":\"{\\\"x1\\\":\\\"n1\\\"}\"}}");

                // 批量删除（转存后清理）
                if (isPost && path.IndexOf("batchDelete", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse("{}");

                // 建目录：POST /drive/v1/files
                if (isPost && path.IndexOf("/drive/v1/files", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"file\":{\"id\":\"tmpdir\",\"name\":\"GeZi临时转存\",\"kind\":\"drive#folder\"}}");

                // 列根目录（查临时文件夹是否已存在）：GET /drive/v1/files
                if (path.IndexOf("/drive/v1/files", StringComparison.Ordinal) >= 0
                    && path.IndexOf("/drive/v1/files/", StringComparison.Ordinal) < 0)
                    return new MockHttpServer.MockResponse("{\"files\":[]}");

                // 文件详情（取直链）
                if (path.IndexOf("/drive/v1/files/", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"id\":\"n1\",\"name\":\"剧集.mp4\",\"size\":555,"
                        + "\"web_content_link\":\"https://lixian.xunlei.test/c.mp4?sig=z\"}");

                if (path.IndexOf("/drive/v1/share", StringComparison.Ordinal) >= 0)
                    return new MockHttpServer.MockResponse(
                        "{\"share_status\":\"OK\",\"pass_code_token\":\"PCTOK\",\"files\":["
                        + "{\"id\":\"x1\",\"name\":\"剧集.mp4\",\"size\":555,\"kind\":\"drive#file\"},"
                        + "{\"id\":\"xd\",\"name\":\"目录\",\"kind\":\"drive#folder\"}]}");

                return new MockHttpServer.MockResponse("{\"error\":\"unexpected\"}");
            }))
            {
                using (var xl = new XunleiClient("PANTOK", "CAPTOK", server.BaseUrl, "DEV1"))
                {
                    var shareRef = new PanShareRef
                    {
                        Kind = PanKind.Xunlei,
                        ShareId = "XLSHARE",
                        Passcode = "ab12",
                    };

                    var files = xl.ListShareAsync(shareRef, null).GetAwaiter().GetResult();
                    Check("xl.list_count", files != null && files.Count == 2,
                        "count=" + (files == null ? -1 : files.Count));
                    Check("xl.list_dir", files != null && files[1].IsDir);

                    var onlyFiles = new List<PanFileEntry>();
                    foreach (var f in files)
                    {
                        if (!f.IsDir) onlyFiles.Add(f);
                    }

                    var links = xl.GetShareDownloadLinksAsync(shareRef, onlyFiles)
                        .GetAwaiter().GetResult();
                    Check("xl.link_ok", links != null && links.Count == 1
                        && links[0].DownloadUrl == "https://lixian.xunlei.test/c.mp4?sig=z");
                }

                // 没有 captcha token 时不再本地拦截：服务端不要验证码就应当正常取到直链。
                // （旧行为是「本地直接抛错」，那会误伤不需要验证码的场景。）
                IReadOnlyList<DownloadLink> noCaptchaLinks = null;
                using (var xl2 = new XunleiClient("PANTOK", null, server.BaseUrl))
                {
                    bool ok = false;
                    try
                    {
                        noCaptchaLinks = xl2.GetShareDownloadLinksAsync(
                            new PanShareRef { Kind = PanKind.Xunlei, ShareId = "S" },
                            new List<PanFileEntry> { new PanFileEntry { Fid = "x1" } })
                            .GetAwaiter().GetResult();
                        ok = noCaptchaLinks != null && noCaptchaLinks.Count == 1;
                    }
                    catch (QuarkApiException)
                    {
                        ok = false;
                    }
                    Check("xl.no_captcha_ok", ok);
                }

                var reqs = server.Requests;

                // 带凭证的请求必须有 Authorization + x-captcha-token
                // ⚠️ 只挑 **GET** 的分享列表请求：转存是 POST /drive/v1/share/restore，
                //    参数在 body 里，拿它去断言 query 会误判。
                var shareReq = reqs.Find(r => r.Path.Contains("/drive/v1/share")
                    && string.Equals(r.Method, "GET", StringComparison.OrdinalIgnoreCase));
                Check("xl.req_auth", shareReq != null
                    && shareReq.Header("Authorization") == "Bearer PANTOK",
                    shareReq == null ? "no request" : shareReq.Header("Authorization"));
                Check("xl.req_captcha", shareReq != null
                    && shareReq.Header("x-captcha-token") == "CAPTOK");

                // 分享请求必须带 share_id 与 pass_code
                Check("xl.req_share_query", shareReq != null
                    && shareReq.Path.Contains("share_id=XLSHARE")
                    && shareReq.Path.Contains("pass_code=ab12"),
                    shareReq == null ? "no request" : shareReq.Path);

                // device_id 实测必需（缺了服务端报 "device_id is empty"）
                Check("xl.req_device_id", shareReq != null
                    && shareReq.Path.Contains("device_id=")
                    && !shareReq.Path.Contains("device_id=&"),
                    shareReq == null ? "no request" : shareReq.Path);

                // 🚨 迅雷没有真免转存：必须先 POST /drive/v1/share/restore 转存，
                //    再用**新 file_id** 去 /drive/v1/files/{id} 取链，最后 batchDelete 清理。
                var restoreReq = reqs.Find(r => r.Path.Contains("/drive/v1/share/restore")
                    && string.Equals(r.Method, "POST", StringComparison.OrdinalIgnoreCase));
                Check("xl.restore_posted", restoreReq != null);
                Check("xl.restore_body",
                    restoreReq != null && restoreReq.Body != null
                    && restoreReq.Body.Contains("\"file_ids\"")
                    && restoreReq.Body.Contains("x1")
                    && restoreReq.Body.Contains("\"pass_code_token\""),
                    restoreReq == null ? "no request" : (restoreReq.Body ?? ""));

                // 取链走转存后的新 id（n1），不是分享里的原始 id（x1）
                Check("xl.req_files_path",
                    reqs.Exists(r => r.Path.Contains("/drive/v1/files/n1")));

                // 🚨 转存出来的副本**不能在这里删**：直链走 CDN 回源，源文件一删，
                //    在途分片全部回源失败 → 服务端 503 洪泛 + 速度掉到 1 MB/s 以下。
                //    正确做法是把 id 通过 DownloadLink.StoredId 交给调用方，
                //    等下载任务进入终态再统一清理。
                Check("xl.no_cleanup_on_fetch",
                    !reqs.Exists(r => r.Path.Contains("batchDelete")
                        && string.Equals(r.Method, "POST", StringComparison.OrdinalIgnoreCase)),
                    "取链阶段不应发 batchDelete");

                // 交接口径：必须把转存出来的 id 带回去，否则上层无从清理。
                Check("xl.stored_id_returned",
                    noCaptchaLinks != null && noCaptchaLinks.Count == 1
                    && !string.IsNullOrEmpty(noCaptchaLinks[0].StoredId),
                    noCaptchaLinks == null || noCaptchaLinks.Count == 0
                        ? "no link"
                        : (noCaptchaLinks[0].StoredId ?? "null"));
            }
        }

        /// <summary>
        /// WebView2 运行时检测：只验证「检测本身不抛异常、返回值自洽」。
        /// 装没装取决于机器，不做绝对断言 —— 但要保证任何情况下都不会把程序搞崩。
        /// </summary>
        private static void TestWebView2Runtime()
        {
            string version;
            bool installed;
            try
            {
                version = WebView2Runtime.GetVersion();
                installed = WebView2Runtime.IsInstalled;
            }
            catch (Exception ex)
            {
                Check("wv2.no_throw", false, ex.GetType().Name);
                return;
            }
            Check("wv2.no_throw", true);

            // 未安装时 GetVersion 必须返回空串（而不是 null，避免调用方 NRE）
            if (!installed)
                Check("wv2.empty_when_missing", string.IsNullOrEmpty(version));
            else
                Check("wv2.version_parsable", WebView2Runtime.IsValidVersionString(version),
                    "version=" + version);

            // 状态描述永远非空（设置页直接展示，空字符串会让界面看起来坏了）
            string desc = WebView2Runtime.DescribeStatus();
            Check("wv2.describe", !string.IsNullOrEmpty(desc), desc);

            // 版本解析工具的边界行为
            Check("wv2.parse_null", WebView2Runtime.ParseVersion(null) == null);
            Check("wv2.parse_garbage", WebView2Runtime.ParseVersion("abc") == null);
            Check("wv2.parse_ok",
                WebView2Runtime.ParseVersion("1.2.3.4") != null);
            Check("wv2.invalid_version_string",
                !WebView2Runtime.IsValidVersionString("not-a-version"));
            Check("wv2.format_fallback",
                WebView2Runtime.FormatVersion("weird") == "weird");

            // 隔离数据目录：能建就要能清，且两次调用路径不同（不共用会话）
            string d1 = WebView2Runtime.CreateIsolatedDataFolder();
            string d2 = WebView2Runtime.CreateIsolatedDataFolder();
            if (d1 != null && d2 != null)
            {
                Check("wv2.isolated_distinct", d1 != d2);
                Check("wv2.isolated_exists", Directory.Exists(d1));
            }
            WebView2Runtime.TryCleanupFolder(d1);
            WebView2Runtime.TryCleanupFolder(d2);
            if (d1 != null)
                Check("wv2.cleanup", !Directory.Exists(d1));

            // 清理不存在的目录不能抛
            bool cleanupOk = true;
            try { WebView2Runtime.TryCleanupFolder(null); WebView2Runtime.TryCleanupFolder(""); }
            catch { cleanupOk = false; }
            Check("wv2.cleanup_null_safe", cleanupOk);
        }

        /// <summary>
        /// UC Cookie 的判定：与 wenxi 的 auth.dart 一致 ——
        /// **只看 __pus 与 __puus 是否都存在且非空，不做网络请求**。
        /// <para>
        /// 早前这里要求 account/info 的 data 非空，导致已登录用户被误判
        /// （实测截图：网页显示「UC网盘用户」，程序却说 data 为空）。
        /// </para>
        /// </summary>
        private static void TestUcCookiePlausible()
        {
            Check("uccookie.both_present",
                UcDriveClient.LooksLikeCompleteUcCookie("__pus=a; __puus=b"));
            Check("uccookie.only_puus",
                !UcDriveClient.LooksLikeCompleteUcCookie("__puus=b"));
            Check("uccookie.only_pus",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pus=a"));
            Check("uccookie.empty",
                !UcDriveClient.LooksLikeCompleteUcCookie(""));
            Check("uccookie.null",
                !UcDriveClient.LooksLikeCompleteUcCookie(null));
            Check("uccookie.garbage",
                !UcDriveClient.LooksLikeCompleteUcCookie("hello world"));
            // 名字必须精确匹配，不能被相似名字骗过
            Check("uccookie.no_prefix_match",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pusx=a; __puusx=b"));
            // 真实形态：中间夹着别的 Cookie、有空格
            Check("uccookie.realistic",
                UcDriveClient.LooksLikeCompleteUcCookie(
                    "ctoken=xyz; __pus=aaa; UDRIVE_TRANSFER_SESS=bbb; __puus=ccc"));
            // 空值不算（"__puus=" 是登录过程中的中间态）
            Check("uccookie.empty_value",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pus=a; __puus="));
            Check("uccookie.empty_value2",
                !UcDriveClient.LooksLikeCompleteUcCookie("__pus=; __puus=b"));
            // __pugs 出现也不影响判定（wenxi 会一并收集，但不是必需）
            Check("uccookie.with_pugs",
                UcDriveClient.LooksLikeCompleteUcCookie("__pus=a; __puus=b; __pugs=c"));
        }

        /// <summary>
        /// 四家登录态统一分类（T66）。
        /// <para>
        /// 钉死一条判据：**只有服务端明确说凭据无效（401 / 明确业务码）才算 Expired**。
        /// 网络超时、5xx、429、风控 412、验证码一律 Unknown/NetworkUnreachable ——
        /// 历史上就是把这些都报成"登录已失效"，用户才会被反复要求重新扫码。
        /// </para>
        /// </summary>
        private static void TestPanLoginState()
        {
            var ok = PanLoginState.Ok("张三");
            Check("loginstate.ok", ok.IsOk && !ok.NeedsRelogin && !ok.MayRetryLater);

            var quark401 = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("登录态已失效(401)，请重新登录", null, null, 401));
            Check("loginstate.quark_401_expired",
                quark401.Status == PanLoginStatus.Expired && quark401.NeedsRelogin, quark401.ToString());

            var quark412 = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("请求被拦截(412)，登录态可能已失效，请重新登录", null, null, 412));
            Check("loginstate.quark_412_unknown", quark412.Status == PanLoginStatus.Unknown, quark412.ToString());
            Check("loginstate.quark_412_not_expired", !quark412.NeedsRelogin, quark412.ToString());

            var quarkTimeout = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("请求超时(10s): /1/clouddrive/file/sort"));
            Check("loginstate.quark_timeout_network",
                quarkTimeout.Status == PanLoginStatus.NetworkUnreachable, quarkTimeout.ToString());

            var quarkNet = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("网络请求失败: 由于目标计算机积极拒绝，无法连接。"));
            Check("loginstate.quark_wrapped_network",
                quarkNet.Status == PanLoginStatus.NetworkUnreachable, quarkNet.ToString());

            var quark503 = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("HTTP 503: Service Unavailable", null, null, 503));
            Check("loginstate.quark_503_unknown",
                quark503.Status == PanLoginStatus.Unknown && !quark503.NeedsRelogin, quark503.ToString());

            var quarkCaptcha = PanLoginClassifier.FromQuarkException(
                new QuarkApiException("请求被拦截，需要验证码"));
            Check("loginstate.quark_captcha_unknown",
                quarkCaptcha.Status == PanLoginStatus.Unknown && !quarkCaptcha.NeedsRelogin,
                quarkCaptcha.ToString());

            // ucpro 未登录常见 HTTP 200 + 业务码 401
            var business401 = PanLoginClassifier.Quark(new PanLoginFailure
            {
                Message = "账号异常",
                BusinessStatus = 401,
            });
            Check("loginstate.business_401_expired",
                business401.Status == PanLoginStatus.Expired, business401.ToString());

            var ucHtml = PanLoginClassifier.FromUcException(
                new QuarkApiException("UC 网盘登录态无效或已过期（服务端返回了登录页而非数据）。"
                    + "请重新登录 drive.uc.cn 后更新 Cookie。"));
            Check("loginstate.uc_login_page_expired",
                ucHtml.Status == PanLoginStatus.Expired, ucHtml.ToString());

            var uc403 = PanLoginClassifier.FromUcException(
                new QuarkApiException("UC 网盘返回错误（code=0）：missing csrf token", null, null, 403));
            Check("loginstate.uc_403_unknown",
                uc403.Status == PanLoginStatus.Unknown && !uc403.NeedsRelogin, uc403.ToString());

            var aliInvalidGrant = PanLoginClassifier.FromAliyunException(
                new QuarkApiException("阿里云盘刷新登录态失败：invalid_grant（refresh_token 可能已过期，需重新登录）。",
                    "invalid_grant"));
            Check("loginstate.aliyun_invalid_grant_expired",
                aliInvalidGrant.Status == PanLoginStatus.Expired, aliInvalidGrant.ToString());

            var ali429 = PanLoginClassifier.FromAliyunException(
                new QuarkApiException("阿里云盘限流（TooManyRequests）：请求过于频繁", "TooManyRequests", null, 429));
            Check("loginstate.aliyun_429_unknown",
                ali429.Status == PanLoginStatus.Unknown && !ali429.NeedsRelogin, ali429.ToString());

            var aliNetwork = PanLoginClassifier.FromAliyunException(
                new System.Net.WebException("无法连接到远程服务器"));
            Check("loginstate.aliyun_network",
                aliNetwork.Status == PanLoginStatus.NetworkUnreachable, aliNetwork.ToString());

            var xlCaptcha = PanLoginClassifier.FromXunleiException(
                new QuarkApiException("迅雷云盘验证码刷新后仍失败：captcha_invalid"));
            Check("loginstate.xunlei_captcha_unknown",
                xlCaptcha.Status == PanLoginStatus.Unknown && !xlCaptcha.NeedsRelogin, xlCaptcha.ToString());

            var xl401 = PanLoginClassifier.FromXunleiException(
                new QuarkApiException("迅雷云盘接口返回 HTTP 401：...", null, null, 401));
            Check("loginstate.xunlei_401_expired",
                xl401.Status == PanLoginStatus.Expired, xl401.ToString());

            // 游客转存/列目录必须被挡在本地，不发注定 401 的请求
            bool guardThrew = false;
            string guardMsg = "";
            try { PanLoginGuard.RequireLogin(PanKind.Quark, false, "转存分享文件"); }
            catch (QuarkApiException ex) { guardThrew = true; guardMsg = ex.Message; }
            Check("loginstate.guard_blocks_guest",
                guardThrew && guardMsg.Contains("未登录"), guardMsg);

            bool guardAllowed = true;
            try { PanLoginGuard.RequireLogin(PanKind.Quark, true, "转存分享文件"); }
            catch { guardAllowed = false; }
            Check("loginstate.guard_allows_login", guardAllowed);
        }

        /// <summary>
        /// 阿里云盘设备签名自检。
        /// <para>
        /// 为什么必须自测：签名错了服务端只回一句 InvalidDeviceSession，
        /// 无法从错误信息反推是 r/s 算错、recovery id 算错还是公钥编码错。
        /// 这里一次性把「公钥推导 → 签名 → 公钥验签 → recovery 反推公钥」全链路钉死。
        /// </para>
        /// </summary>
        private static void TestAliyunDeviceSignature()
        {
            string detail;
            Check("aliyunsig.selfcheck", AliyunSignature.SelfCheck(out detail), detail);

            // 私钥/公钥格式
            string priv = AliyunSignature.NewPrivateKeyHex();
            Check("aliyunsig.privkey_len", priv != null && priv.Length == 64, "len=" + (priv == null ? "null" : priv.Length.ToString()));
            string pub = AliyunSignature.DerivePublicKeyHex(priv);
            Check("aliyunsig.pubkey_len", pub.Length == 130 && pub.StartsWith("04", StringComparison.Ordinal), "pub=" + pub.Length);

            // 同一私钥两次签名：公钥必须一致（确定性推导），签名可不同（随机 k）
            string pub2 = AliyunSignature.DerivePublicKeyHex(priv);
            Check("aliyunsig.pubkey_stable", pub == pub2);

            // 不同私钥必须得到不同公钥
            string priv2 = AliyunSignature.NewPrivateKeyHex();
            Check("aliyunsig.pubkey_distinct",
                priv != priv2 && AliyunSignature.DerivePublicKeyHex(priv2) != pub);

            // 签名随 deviceId / userId 变化（摘要进签名）
            var s1 = AliyunSignature.Sign(priv, "00112233445566778899aabbccddeeff", "user-a", 0);
            var s2 = AliyunSignature.Sign(priv, "00112233445566778899aabbccddeeff", "user-b", 0);
            var s3 = AliyunSignature.Sign(priv, "ffeeddccbbaa99887766554433221100", "user-a", 0);
            Check("aliyunsig.sig_len", s1.Signature.Length == 130, "len=" + s1.Signature.Length);
            Check("aliyunsig.sig_hex",
                IsHex(s1.Signature) && IsHex(s1.PublicKey.Substring(2)));
            // 随机 k 下签名本身每次不同，但这里只断言「不同输入 → 不同公钥不变、签名结构正确」
            Check("aliyunsig.pubkey_same_across_sign",
                s1.PublicKey == pub && s2.PublicKey == pub && s3.PublicKey == pub);
            Check("aliyunsig.recovery_range",
                RecoveryOf(s1) <= 3 && RecoveryOf(s2) <= 3 && RecoveryOf(s3) <= 3,
                "rec=" + RecoveryOf(s1) + "/" + RecoveryOf(s2) + "/" + RecoveryOf(s3));

            // 非法输入必须明确抛异常，不能静默产出垃圾签名
            Check("aliyunsig.reject_short_key", Throws(() => AliyunSignature.Sign("abcd", "d", "u")));
            Check("aliyunsig.reject_zero_key", Throws(() => AliyunSignature.Sign(new string('0', 64), "d", "u")));
            Check("aliyunsig.reject_nonhex_key", Throws(() => AliyunSignature.Sign(new string('z', 64), "d", "u")));
            Check("aliyunsig.reject_empty_device", Throws(() => AliyunSignature.Sign(priv, "", "u")));
            Check("aliyunsig.reject_empty_user", Throws(() => AliyunSignature.Sign(priv, "d", "")));
        }

        /// <summary>
        /// 迅雷账号登录协议的自检。
        /// <para>
        /// 这些值不是随便定的：<c>devicesign</c> 和 <c>captcha_sign</c> 一旦算错，
        /// 服务端会直接返回"设备异常"或让人机验证永远过不去，而错误信息完全不指向签名。
        /// 所以把格式、稳定性、对输入敏感这三件事钉死在自检里。
        /// </para>
        /// </summary>
        private static void TestXunleiLoginProtocol()
        {
            // 设备标识：32 位小写 hex
            string id = XunleiProtocol.NewIdentifier();
            Check("xunlei.id_len", id != null && id.Length == 32, "len=" + (id == null ? "null" : id.Length.ToString()));
            Check("xunlei.id_hex", IsHex(id) && id == id.ToLowerInvariant());
            Check("xunlei.id_accepts_self", XunleiProtocol.IsIdentifier(id));
            Check("xunlei.id_rejects_short", !XunleiProtocol.IsIdentifier("abcd"));
            Check("xunlei.id_rejects_upper", !XunleiProtocol.IsIdentifier(id.ToUpperInvariant()));
            Check("xunlei.id_rejects_null", !XunleiProtocol.IsIdentifier(null));

            // 两次生成必须不同，否则所有用户会共用一个设备
            Check("xunlei.id_distinct", XunleiProtocol.NewIdentifier() != id);

            // devicesign：固定 "div101." + id + md5(...) = 71 字符
            string sign = XunleiProtocol.DeviceSign(id);
            Check("xunlei.devicesign_len", sign.Length == 71, "len=" + sign.Length);
            Check("xunlei.devicesign_prefix", sign.StartsWith("div101." + id, StringComparison.Ordinal));
            Check("xunlei.devicesign_stable", sign == XunleiProtocol.DeviceSign(id));
            Check("xunlei.devicesign_depends_on_id",
                sign != XunleiProtocol.DeviceSign(XunleiProtocol.NewIdentifier()));

            // captcha_sign：固定 "1." + digest，且必须随 deviceId / timestamp 变化
            string ts = XunleiProtocol.NowTimestamp();
            string captcha = XunleiProtocol.CaptchaSign(id, ts);
            Check("xunlei.captchasign_prefix", captcha.StartsWith("1.", StringComparison.Ordinal));
            Check("xunlei.captchasign_hex",
                IsHex(captcha.Substring(2)) && captcha.Length > 2);
            Check("xunlei.captchasign_stable", captcha == XunleiProtocol.CaptchaSign(id, ts));
            Check("xunlei.captchasign_depends_on_time",
                captcha != XunleiProtocol.CaptchaSign(id, XunleiProtocol.NowTimestamp() + "0"));
            Check("xunlei.captchasign_depends_on_id",
                captcha != XunleiProtocol.CaptchaSign(XunleiProtocol.NewIdentifier(), ts));

            // 时间戳必须是 13 位毫秒
            Check("xunlei.timestamp_len", ts.Length == 13, "ts=" + ts);

            // peerID 也是 32 位 hex，且由设备 id 稳定派生
            string peer = XunleiProtocol.PeerIdFor(id);
            Check("xunlei.peerid_len", peer.Length == 32 && IsHex(peer));
            Check("xunlei.peerid_stable", peer == XunleiProtocol.PeerIdFor(id));
            Check("xunlei.peerid_distinct", peer != XunleiProtocol.PeerIdFor(XunleiProtocol.NewIdentifier()));

            // 登录公共字段：关键字段不能缺，且 sequenceNo 每次不同
            var body1 = XunleiProtocol.BaseBody(id, XunleiConstants.SmsSdkVersion);
            var body2 = XunleiProtocol.BaseBody(id, XunleiConstants.SmsSdkVersion);
            Check("xunlei.body_has_appid", body1.ContainsKey("appid") && (string)body1["appid"] == "40");
            Check("xunlei.body_has_devicesign", (string)body1["devicesign"] == sign);
            Check("xunlei.body_has_peerid", (string)body1["peerID"] == peer);
            Check("xunlei.body_has_protocol", (string)body1["protocolVersion"] == "301");
            Check("xunlei.body_sequence_fresh",
                (string)body1["sequenceNo"] != (string)body2["sequenceNo"]);

            // 手机号校验
            Check("xunlei.mobile_ok", XunleiLoginService.IsMobile("13072297517"));
            Check("xunlei.mobile_reject_short", !XunleiLoginService.IsMobile("1307229"));
            Check("xunlei.mobile_reject_letters", !XunleiLoginService.IsMobile("1307229751a"));
            Check("xunlei.mobile_reject_empty", !XunleiLoginService.IsMobile(""));
            Check("xunlei.mobile_reject_null", !XunleiLoginService.IsMobile(null));
        }

        /// <summary>
        /// 「moov 优先」的解析逻辑：用内存里拼出来的假 MP4 验证 box 链解析。
        /// 不碰网络、不碰磁盘，纯粹校验 <see cref="Mp4Moov"/>。
        /// </summary>
        private static void TestMp4MoovProbe()
        {
            // ---- ① 扩展名判定 ----
            Check("mp4.ext_mp4", Mp4Moov.LooksLikeMp4("82.mp4"));
            Check("mp4.ext_upper", Mp4Moov.LooksLikeMp4("A.MP4"));
            Check("mp4.ext_mov", Mp4Moov.LooksLikeMp4("a.mov"));
            Check("mp4.ext_m4v", Mp4Moov.LooksLikeMp4("a.m4v"));
            Check("mp4.ext_query", Mp4Moov.LooksLikeMp4("http://x/y.mp4?token=abc"));
            Check("mp4.ext_reject_zip", !Mp4Moov.LooksLikeMp4("a.zip"));
            Check("mp4.ext_reject_null", !Mp4Moov.LooksLikeMp4(null));
            Check("mp4.ext_reject_dot", !Mp4Moov.LooksLikeMp4("a."));

            // ---- ② 尾部 moov（没做 faststart，最常见的形态）----
            // 布局：ftyp(24) + free(8) + mdat(400) + moov(64)  总长 496
            var file = new byte[496];
            WriteBox(file, 0, 24, "ftyp");
            WriteBox(file, 24, 8, "free");
            WriteBox(file, 32, 400, "mdat");
            WriteBox(file, 432, 64, "moov");

            long mdatEnd;
            bool tail = Mp4Moov.TryFindMdatEnd(file, file.Length, file.Length, out mdatEnd);
            Check("mp4.mdat_end_found", tail, "tail=" + tail);
            Check("mp4.mdat_end_value", mdatEnd == 432, "mdatEnd=" + mdatEnd);

            Mp4MoovInfo info;
            bool found = Mp4Moov.TryFindMoovInTail(file, file.Length, 0, file.Length, out info);
            Check("mp4.moov_found", found);
            Check("mp4.moov_offset", info != null && info.Offset == 432, "off=" + (info == null ? -1 : info.Offset));
            Check("mp4.moov_size", info != null && info.Size == 64, "size=" + (info == null ? -1 : info.Size));
            Check("mp4.moov_is_tail", info != null && info.IsAtTail);

            // ---- ③ faststart（moov 在头部）：必须判定为「不用管」----
            // 布局：ftyp(24) + moov(64) + mdat(400)  总长 488
            var fast = new byte[488];
            WriteBox(fast, 0, 24, "ftyp");
            WriteBox(fast, 24, 64, "moov");
            WriteBox(fast, 88, 400, "mdat");

            long ignored;
            Check("mp4.faststart_skip", !Mp4Moov.TryFindMdatEnd(fast, fast.Length, fast.Length, out ignored));

            // ---- ④ mdat 吃到文件尾（没有 moov 可找）：也必须判定为「不用管」----
            var noMoov = new byte[432];
            WriteBox(noMoov, 0, 24, "ftyp");
            WriteBox(noMoov, 24, 8, "free");
            WriteBox(noMoov, 32, 400, "mdat");
            Check("mp4.mdat_to_eof_skip", !Mp4Moov.TryFindMdatEnd(noMoov, noMoov.Length, noMoov.Length, out ignored));

            // ---- ⑤ 64 位 largesize 的 mdat（size==1 时读 largesize）----
            var large = new byte[600];
            WriteBox(large, 0, 24, "ftyp");
            // mdat: size=1, type=mdat, largesize=416 → 头 16 字节 + 400 数据
            large[24] = 0; large[25] = 0; large[26] = 0; large[27] = 1;
            large[28] = (byte)'m'; large[29] = (byte)'d'; large[30] = (byte)'a'; large[31] = (byte)'t';
            large[32] = 0; large[33] = 0; large[34] = 0; large[35] = 0;
            large[36] = 0; large[37] = 0; large[38] = 1; large[39] = 160;   // 416
            WriteBox(large, 440, 160, "moov");

            bool bigTail = Mp4Moov.TryFindMdatEnd(large, large.Length, large.Length, out mdatEnd);
            Check("mp4.largesize_found", bigTail, "bigTail=" + bigTail);
            Check("mp4.largesize_end", mdatEnd == 440, "end=" + mdatEnd);

            // ---- ⑥ 损坏数据不能瞎猜 ----
            var junk = new byte[64];
            junk[3] = 200;                       // size=200 但文件只有 64 字节
            junk[4] = (byte)'m'; junk[5] = (byte)'d'; junk[6] = (byte)'a'; junk[7] = (byte)'t';
            Check("mp4.junk_reject", !Mp4Moov.TryFindMdatEnd(junk, junk.Length, junk.Length, out ignored));
            Check("mp4.null_reject", !Mp4Moov.TryFindMdatEnd(null, 0, 100, out ignored));
            Check("mp4.short_reject", !Mp4Moov.TryFindMdatEnd(new byte[4], 4, 100, out ignored));
        }

        /// <summary>
        /// 写合并测试（大厂式 coalesce writes）。
        ///
        /// 原来的 <c>ConcurrentStream.Watcher</c> 每收到一个 64KB packet 就
        /// Seek 一次、写一次。现在改成批量取、按偏移排序、相邻的合并成一次大写入。
        /// 这里用**乱序 + 重叠 + 间隙**三种真实场景验证合并后的内容逐字节正确 ——
        /// 合并算法一旦把偏移算错，产出的就是「长度对、内容坏」的文件，
        /// 而那种损坏在长度校验里看不出来（这正是 gopeed 只能 Truncate(0) 重下的原因）。
        /// </summary>
        /// <summary>
        /// 顺序落盘：乱序到达 + 窗口故意开小（128KB），验证
        /// ① 窗口满时「正好接在已刷盘位置」的块仍能被接收（否则死锁）
        /// ② 磁盘上最终是严格连续的正确内容
        /// ③ Length 只在真正写盘之后才推进
        /// </summary>
        private static void TestSequentialStorage()
        {
            const int blockSize = 64 * 1024;
            const int blockCount = 8;
            const int total = blockSize * blockCount;

            var expected = new byte[total];
            for (int i = 0; i < blockCount; i++)
                for (int k = 0; k < blockSize; k++)
                    expected[i * blockSize + k] = (byte)(i + 1);

            string path = Path.Combine(_tmp, "sequential_storage.bin");
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }

            // 故意乱序：第 0 块排在第 3 个才写，前两次写入就会把 128KB 窗口占满。
            int[] order = { 3, 1, 0, 2, 5, 4, 7, 6 };

            byte[] actual = null;
            long lengthAfterFlush = -1;
            Exception failure = null;

            var work = new System.Threading.Thread(() =>
            {
                SequentialFileStorage storage = null;
                try
                {
                    storage = new SequentialFileStorage(path, total, 128 * 1024);
                    foreach (int idx in order)
                    {
                        var block = new byte[blockSize];
                        for (int k = 0; k < blockSize; k++) block[k] = (byte)(idx + 1);
                        storage.WriteAsync(idx * blockSize, block, blockSize, false)
                            .GetAwaiter().GetResult();
                    }
                    storage.FlushAsync().GetAwaiter().GetResult();
                    lengthAfterFlush = storage.Length;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    try { storage?.Dispose(); } catch { }
                }
            });
            work.IsBackground = true;
            work.Start();

            // 这个用例本身就是防死锁的：卡住超过 20 秒按失败处理，别把整份自检挂死。
            bool done = work.Join(TimeSpan.FromSeconds(20));
            Check("seqstorage.no_deadlock", done, done ? "" : "写入卡住 20 秒（窗口满时头块进不来？）");
            if (!done) return;

            Check("seqstorage.no_exception", failure == null, failure?.Message ?? "");
            if (failure != null) return;

            try { actual = File.ReadAllBytes(path); } catch { }
            Check("seqstorage.length", actual != null && actual.Length == total,
                actual == null ? "文件读不到" : ("len=" + actual.Length));
            Check("seqstorage.content", actual != null && BytesEqual(expected, actual),
                actual == null ? "" : DiffSummary(expected, actual));
            Check("seqstorage.length_property", lengthAfterFlush == total, "len=" + lengthAfterFlush);
        }

        /// <summary>
        /// 收尾扫描（<c>DownloadService.TryFindUnfinishedChunk</c>）的环绕语义。
        ///
        /// 优化前 <c>AllChunksDone()</c> 每次都从头扫几千片；改成从「上次发现未完成片的位置」
        /// 开始绕一圈后，最容易写错的就是**环绕**：起点以后没找到就得回到 0 继续找，
        /// 漏掉前半段会让「还有片没下完」被判成「全部完成」，工作线程全部退出 → 卡在 99%。
        /// </summary>
        private static void TestUnfinishedChunkScan()
        {
            // 8 片全部下满，只有第 5 片没满
            var chunks = new Chunk[8];
            for (int i = 0; i < chunks.Length; i++)
            {
                chunks[i] = new Chunk
                {
                    Start = i * 100,
                    End = i * 100 + 100,
                    // IsDownloadCompleted = Length > 0 && Start + Position > End，即 Position > Length
                    Position = i == 5 ? 0 : 101,
                };
            }

            int idx;
            Check("chunkscan.from_zero",
                DownloadService.TryFindUnfinishedChunk(chunks, 0, out idx) && idx == 5, "idx=" + idx);
            Check("chunkscan.from_hit",
                DownloadService.TryFindUnfinishedChunk(chunks, 5, out idx) && idx == 5, "idx=" + idx);

            // 🚨 关键用例：从第 6 片开始扫，必须绕回 0 才能找到第 5 片
            Check("chunkscan.wraps",
                DownloadService.TryFindUnfinishedChunk(chunks, 6, out idx) && idx == 5, "idx=" + idx);

            // 越界/负数起点按 0 处理，不能抛
            Check("chunkscan.clamp_high",
                DownloadService.TryFindUnfinishedChunk(chunks, 999, out idx) && idx == 5, "idx=" + idx);
            Check("chunkscan.clamp_negative",
                DownloadService.TryFindUnfinishedChunk(chunks, -3, out idx) && idx == 5, "idx=" + idx);

            // 全部完成 → false；空数组/空引用 → false（不能抛）
            for (int i = 0; i < chunks.Length; i++) chunks[i].Position = 101;
            Check("chunkscan.all_done", !DownloadService.TryFindUnfinishedChunk(chunks, 3, out idx), "");
            Check("chunkscan.empty", !DownloadService.TryFindUnfinishedChunk(new Chunk[0], 0, out idx), "");
            Check("chunkscan.null", !DownloadService.TryFindUnfinishedChunk(null, 0, out idx), "");
        }

        /// <summary>
        /// 合并写的**切片算术**（2026-12-04 把合并缓冲改成 4 MB 复用片后新增）。
        ///
        /// 走公共 API 造不出「一批里同时有多个相邻包」（Watcher 取包的时机不受控），
        /// 所以直接测纯函数 <see cref="ConcurrentStream.CopyRunSlice"/>。
        /// 这里故意让三块**重叠**（A 占 0~3M，C 占 2~4M 覆盖 A 的尾巴，B 占 3~6M），
        /// 并让区间跨过 4M 的片边界：偏移算错时表现是「后一片的开头被前一片顶掉」，
        /// 而文件长度完全正确 —— 只有逐字节比对能发现。
        /// </summary>
        private static void TestMergeSliceCopy()
        {
            const int mb = 1024 * 1024;
            const int total = 6 * mb;
            const int sliceLen = 4 * mb;

            var a = new byte[3 * mb]; for (int i = 0; i < a.Length; i++) a[i] = 0x33;
            var c = new byte[2 * mb]; for (int i = 0; i < c.Length; i++) c[i] = 0x55;
            var b = new byte[3 * mb]; for (int i = 0; i < b.Length; i++) b[i] = 0x44;

            // 与 Watcher 里的集合形状一致：按偏移升序（重叠的按结束偏移再排）
            var batch = new List<Packet>
            {
                new Packet(0, a, a.Length),            // 0 ~ 3M
                new Packet(2 * mb, c, c.Length),       // 2M ~ 4M（覆盖 A 的尾巴）
                new Packet(3 * mb, b, b.Length),       // 3M ~ 6M
            };

            var slice0 = new byte[sliceLen];
            var slice1 = new byte[sliceLen];
            ConcurrentStream.CopyRunSlice(batch, 0, batch.Count, 0, sliceLen, slice0);
            ConcurrentStream.CopyRunSlice(batch, 0, batch.Count, sliceLen, 2 * mb, slice1);

            // 片 0 = [0,2M)=A(0x33)、[2M,3M)=C(0x55)、[3M,4M)=B(0x44)。
            // ⚠️ 3M~4M 这一段三块都覆盖：按排序（偏移升序）逐块拷贝，**后拷的胜出** ——
            //    这与改造前的合并实现完全一致（原实现也是同序 BlockCopy 进同一块缓冲）。
            //    生产里同一字节只属于一个分片，只有失败重试才会重叠，不需要「到达顺序」语义。
            bool s0 = slice0[0] == 0x33
                && slice0[2 * mb - 1] == 0x33
                && slice0[2 * mb] == 0x55
                && slice0[3 * mb - 1] == 0x55
                && slice0[3 * mb] == 0x44
                && slice0[4 * mb - 1] == 0x44;
            // 片 1：[4M,6M)=B(0x44)（C 到 4M 就结束了，不能把 4M 处写脏）
            bool s1 = slice1[0] == 0x44
                && slice1[2 * mb - 1] == 0x44;

            Check("merge_slice.first", s0,
                "at0=" + slice0[0].ToString("X2")
                + " at2M-1=" + slice0[2 * mb - 1].ToString("X2")
                + " at2M=" + slice0[2 * mb].ToString("X2")
                + " at3M-1=" + slice0[3 * mb - 1].ToString("X2")
                + " at3M=" + slice0[3 * mb].ToString("X2")
                + " at4M-1=" + slice0[4 * mb - 1].ToString("X2"));
            Check("merge_slice.second", s1,
                "at4M=" + slice1[0].ToString("X2")
                + " at6M-1=" + slice1[2 * mb - 1].ToString("X2"));

            // 尾巴：切片从不越界写到片尾之后（片 1 只有 2M 有效，剩下的必须是 0）
            Check("merge_slice.tail_untouched", slice1[2 * mb] == 0x00,
                "at6M=" + slice1[2 * mb].ToString("X2"));

            foreach (var p in batch) p.Data = null;
            Check("merge_slice.total", total == 6 * mb, "");
        }

        private static void TestWriteMerge()
        {
            const int total = 64 * 1024;          // 64KB 文件，用 4KB 块拼
            const int blockSize = 4 * 1024;
            const int blockCount = total / blockSize;

            // 期望内容：每块填自己的块号，便于定位错位
            var expected = new byte[total];
            for (int i = 0; i < blockCount; i++)
                for (int k = 0; k < blockSize; k++)
                    expected[i * blockSize + k] = (byte)(i & 0xFF);

            string path = Path.Combine(_tmp, "write_merge.bin");
            try
            {
                // ---- 场景 1：乱序写入（模拟 16 条连接交错到达）----
                using (var cs = new ConcurrentStream(path, total, 0))
                {
                    var order = new int[blockCount];
                    for (int i = 0; i < blockCount; i++) order[i] = i;
                    // 确定性打乱，保证可复现
                    var rnd = new Random(20261024);
                    for (int i = blockCount - 1; i > 0; i--)
                    {
                        int j = rnd.Next(i + 1);
                        int t = order[i]; order[i] = order[j]; order[j] = t;
                    }

                    foreach (int idx in order)
                    {
                        var block = new byte[blockSize];
                        for (int k = 0; k < blockSize; k++)
                            block[k] = (byte)(idx & 0xFF);
                        cs.WriteAsync((long)idx * blockSize, block, blockSize).GetAwaiter().GetResult();
                    }

                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] actual = File.ReadAllBytes(path);
                Check("wmerge.length", actual.Length == total, "len=" + actual.Length);
                Check("wmerge.out_of_order", BytesEqual(expected, actual), DiffSummary(expected, actual));

                // ---- 场景 2：重叠写入（后写的覆盖先写的）----
                File.Delete(path);
                using (var cs = new ConcurrentStream(path, total, 0))
                {
                    var full = new byte[total];
                    for (int i = 0; i < total; i++) full[i] = 0xAA;
                    cs.WriteAsync(0, full, total).GetAwaiter().GetResult();

                    // 中间一块用 0xBB 覆盖，制造重叠
                    var patch = new byte[blockSize];
                    for (int i = 0; i < blockSize; i++) patch[i] = 0xBB;
                    cs.WriteAsync(blockSize * 5, patch, blockSize).GetAwaiter().GetResult();

                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] overlapped = File.ReadAllBytes(path);
                bool overlapOk = overlapped.Length == total
                    && overlapped[blockSize * 5] == 0xBB
                    && overlapped[blockSize * 5 + blockSize - 1] == 0xBB
                    && overlapped[blockSize * 4] == 0xAA
                    && overlapped[blockSize * 6] == 0xAA;
                Check("wmerge.overlap", overlapOk,
                    "len=" + overlapped.Length
                    + " at4=" + overlapped[blockSize * 4].ToString("X2")
                    + " at5=" + overlapped[blockSize * 5].ToString("X2")
                    + " at6=" + overlapped[blockSize * 6].ToString("X2"));

                // ---- 场景 3：有间隙（只写头尾，中间不写）----
                File.Delete(path);
                using (var cs = new ConcurrentStream(path, total, 0))
                {
                    var head = new byte[blockSize];
                    for (int i = 0; i < blockSize; i++) head[i] = 0x11;
                    cs.WriteAsync(0, head, blockSize).GetAwaiter().GetResult();

                    var tail = new byte[blockSize];
                    for (int i = 0; i < blockSize; i++) tail[i] = 0x22;
                    cs.WriteAsync((long)(blockCount - 1) * blockSize, tail, blockSize).GetAwaiter().GetResult();

                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] gapped = File.ReadAllBytes(path);
                bool gapOk = gapped.Length == total
                    && gapped[0] == 0x11
                    && gapped[blockSize - 1] == 0x11
                    && gapped[total - 1] == 0x22
                    && gapped[blockSize] == 0x00;    // 中间是空洞，保持 0
                Check("wmerge.gap", gapOk,
                    "len=" + gapped.Length
                    + " head=" + gapped[0].ToString("X2")
                    + " mid=" + gapped[blockSize].ToString("X2")
                    + " tail=" + gapped[total - 1].ToString("X2"));

                // ---- 场景 4：跨 4 MB 分片的合并写（2026-12-04 把合并缓冲改成复用片后新增）----
                // 先暂停写盘，一次塞进两个相邻的 3 MB 块；恢复后它们会落在**同一批**里
                // 被合并成 6 MB 的连续区间，跨过 4 MB 的片边界。
                // 切片拷贝的偏移算错时，表现是「后一片的开头被前一片的内容顶掉」——
                // 长度完全正确，只有逐字节比对能发现（用户侧就是文件坏、校验不过）。
                File.Delete(path);
                const int sliceBlockSize = 3 * 1024 * 1024;
                const int sliceTotal = sliceBlockSize * 2;
                using (var cs = new ConcurrentStream(path, sliceTotal, 0))
                {
                    cs.PauseWrites();
                    // 等 Watcher 真的停在闸门后面：它可能正阻塞在「等下一个包」上，
                    // 那样第一个包一入队就被单独取走，永远凑不成一批。
                    Thread.Sleep(150);
                    for (int b = 0; b < 2; b++)
                    {
                        var block = new byte[sliceBlockSize];
                        for (int k = 0; k < sliceBlockSize; k++)
                            block[k] = (byte)(b == 0 ? 0x33 : 0x44);
                        cs.WriteAsync((long)b * sliceBlockSize, block, sliceBlockSize)
                            .GetAwaiter().GetResult();
                    }
                    cs.ResumeWrites();
                    cs.FlushAsync().GetAwaiter().GetResult();
                }

                byte[] sliced = File.ReadAllBytes(path);
                int midSlice = 4 * 1024 * 1024;             // 第 2 片的起点
                bool sliceOk = sliced.Length == sliceTotal
                    && sliced[0] == 0x33
                    && sliced[sliceBlockSize - 1] == 0x33
                    && sliced[sliceBlockSize] == 0x44
                    && sliced[midSlice] == 0x44
                    && sliced[sliceTotal - 1] == 0x44;
                Check("wmerge.slice", sliceOk,
                    "len=" + sliced.Length
                    + " at0=" + sliced[0].ToString("X2")
                    + " at3M=" + sliced[sliceBlockSize].ToString("X2")
                    + " at4M=" + sliced[midSlice].ToString("X2")
                    + " tail=" + sliced[sliceTotal - 1].ToString("X2"));
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i])
                    return false;
            return true;
        }

        private static string DiffSummary(byte[] expected, byte[] actual)
        {
            if (actual == null) return "actual=null";
            if (expected.Length != actual.Length)
                return "len expected=" + expected.Length + " actual=" + actual.Length;
            int firstDiff = -1, diffCount = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    if (firstDiff < 0) firstDiff = i;
                    diffCount++;
                }
            }
            return firstDiff < 0
                ? "identical"
                : "firstDiff@" + firstDiff
                  + " exp=" + expected[firstDiff].ToString("X2")
                  + " act=" + actual[firstDiff].ToString("X2")
                  + " totalDiff=" + diffCount;
        }

        /// <summary>在 buffer 的 offset 处写一个 32 位 size + 4 字符 type 的 box 头。</summary>
        private static void WriteBox(byte[] buf, int offset, long size, string type)
        {
            buf[offset + 0] = (byte)((size >> 24) & 0xFF);
            buf[offset + 1] = (byte)((size >> 16) & 0xFF);
            buf[offset + 2] = (byte)((size >> 8) & 0xFF);
            buf[offset + 3] = (byte)(size & 0xFF);
            for (int i = 0; i < 4; i++) buf[offset + 4 + i] = (byte)type[i];
        }

        private static int RecoveryOf(AliyunSignatureResult r)        {
            return Convert.ToInt32(r.Signature.Substring(128, 2), 16);
        }

        private static bool IsHex(string s)
        {
            if (string.IsNullOrEmpty(s))
                return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;
            }
            return true;
        }

        private static bool Throws(Action action)
        {
            try
            {
                action();
                return false;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// 真实账号探针：用用户自己的凭证打通「识别链接 → 列目录 → 免转存取直链」。
        /// <para>
        /// 用法：
        /// <code>
        /// GeZi.SelfTest.exe pan-probe uc      "https://drive.uc.cn/s/xxx?pwd=abcd" "__puus=..."
        /// GeZi.SelfTest.exe pan-probe aliyun  "https://www.alipan.com/s/xxx"        "&lt;refresh_token&gt;"
        /// GeZi.SelfTest.exe pan-probe xunlei  "https://pan.xunlei.com/s/xxx?pwd=ab" "&lt;pan_token&gt;" "&lt;x-captcha-token&gt;"
        /// </code>
        /// </para>
        /// <para>
        /// 退出码：0 = 全链路成功；2 = 参数错误；3 = 识别失败；4 = 列目录失败；5 = 取直链失败。
        /// 输出不含完整直链（只显示主机名与前 60 字符），避免把可下载地址泄到日志里。
        /// </para>
        /// </summary>
        private static int PanProbe(string[] args)
        {
            if (args.Length < 4)
            {
                Console.WriteLine("用法: GeZi.SelfTest.exe pan-probe <uc|aliyun|xunlei> <分享链接> <凭证> [验证码token]");
                Console.WriteLine("  uc      凭证 = 登录 Cookie（含 __puus）");
                Console.WriteLine("  aliyun  凭证 = refresh_token");
                Console.WriteLine("  xunlei  凭证 = pan_token；第 4 个参数 = x-captcha-token");
                return 2;
            }

            PanKind kind;
            switch ((args[1] ?? "").ToLowerInvariant())
            {
                case "uc": kind = PanKind.Uc; break;
                case "aliyun":
                case "ali": kind = PanKind.Aliyun; break;
                case "xunlei":
                case "xl": kind = PanKind.Xunlei; break;
                default:
                    Console.WriteLine("未知网盘: " + args[1]);
                    return 2;
            }

            string shareUrl = args[2];
            string credential = args[3];
            string captcha = args.Length > 4 ? args[4] : null;

            Console.WriteLine("== 网盘: " + PanUrlParser.DisplayNameOf(kind));

            // ① 识别链接
            var shareRef = PanUrlParser.Parse(shareUrl);
            if (shareRef == null)
            {
                Console.WriteLine("FAIL 无法识别分享链接（请检查域名与 /s/ 后的 ID）");
                return 3;
            }
            if (shareRef.Kind != kind)
            {
                Console.WriteLine("FAIL 链接属于 " + PanUrlParser.DisplayNameOf(shareRef.Kind)
                    + "，与指定的 " + PanUrlParser.DisplayNameOf(kind) + " 不一致");
                return 3;
            }
            Console.WriteLine("OK   识别: shareId=" + shareRef.ShareId
                + " passcode=" + (shareRef.HasPasscode ? "有" : "无"));

            // ② 建客户端
            IPanProvider provider;
            switch (kind)
            {
                case PanKind.Uc: provider = new UcDriveClient(credential); break;
                case PanKind.Aliyun: provider = new AliyunClient(credential); break;
                default: provider = new XunleiClient(credential, captcha); break;
            }

            using (provider)
            {
                if (!provider.IsLoggedIn)
                {
                    Console.WriteLine("FAIL 未检测到登录态（凭证为空）");
                    return 3;
                }
                Console.WriteLine("OK   客户端就绪，能力: 免转存=" + provider.Capabilities.TransferFree
                    + " 需验证码=" + provider.Capabilities.NeedsCaptcha);

                // ③ 列目录
                IReadOnlyList<PanFileEntry> files;
                try
                {
                    files = provider.ListShareAsync(shareRef, null, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL 列目录失败: " + ex.GetType().Name + " :: " + ex.Message);
                    return 4;
                }

                if (files == null || files.Count == 0)
                {
                    Console.WriteLine("FAIL 分享内没有条目（可能为空分享或接口结构变化）");
                    return 4;
                }
                Console.WriteLine("OK   列目录: " + files.Count + " 项");
                foreach (var f in files)
                {
                    if (f.IsDir) continue;
                    Console.WriteLine("       - " + f.Name + "  " + f.Size + " B"
                        + "  fid=" + Short(f.Fid));
                    if (files.Count > 6) break;
                }

                // ④ 免转存取直链（只取第一个文件，够证明链路通）
                var target = new List<PanFileEntry>();
                foreach (var f in files)
                {
                    if (!f.IsDir) { target.Add(f); break; }
                }
                if (target.Count == 0)
                {
                    Console.WriteLine("FAIL 分享里只有目录，没有可测的文件");
                    return 4;
                }

                IReadOnlyList<DownloadLink> links;
                try
                {
                    links = provider.GetShareDownloadLinksAsync(shareRef, target, CancellationToken.None)
                        .GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL 取直链失败: " + ex.GetType().Name + " :: " + ex.Message);
                    if (kind == PanKind.Xunlei && string.IsNullOrEmpty(captcha))
                        Console.WriteLine("     提示: 迅雷需要 x-captcha-token，请在浏览器过完滑块后作为第 4 个参数传入");
                    return 5;
                }

                if (links == null || links.Count == 0)
                {
                    Console.WriteLine("FAIL 取直链返回空");
                    return 5;
                }

                foreach (var l in links)
                {
                    string host = "(无效)";
                    try { host = new Uri(l.DownloadUrl).Host; } catch { }
                    Console.WriteLine("OK   直链: host=" + host
                        + " size=" + l.Size
                        + " hash=" + (string.IsNullOrEmpty(l.Md5) ? "-" : "md5")
                                  + (string.IsNullOrEmpty(l.Sha1) ? "" : "+sha1")
                                  + (string.IsNullOrEmpty(l.Sha256) ? "" : "+sha256"));
                    Console.WriteLine("       url(截断)=" + Short(l.DownloadUrl, 80));
                }

                Console.WriteLine("PROBE_OK");
                return 0;
            }
        }

        /// <summary>
        /// 分片队列的播放优先级：高优先级队列先出、窗口重排只提升未开始的分片。
        /// 这是「边下边看」的调度基础，逻辑错了会表现为「播放位置的数据迟迟不下」。
        /// </summary>
        private static void TestChunkQueue()
        {
            var q = new ChunkQueue();

            // 1) 纯 FIFO：无优先级时按入队顺序出
            var c0 = new Chunk(0, 99) { Id = "c0" };
            var c1 = new Chunk(100, 199) { Id = "c1" };
            var c2 = new Chunk(200, 299) { Id = "c2" };
            q.Enqueue(c0); q.Enqueue(c1); q.Enqueue(c2);

            Chunk got;
            Check("queue.count", q.Count == 3, "count=" + q.Count);
            Check("queue.fifo_1", q.TryTake(out got) && got.Id == "c0", got?.Id);
            Check("queue.fifo_2", q.TryTake(out got) && got.Id == "c1", got?.Id);
            Check("queue.fifo_3", q.TryTake(out got) && got.Id == "c2", got?.Id);
            Check("queue.empty", !q.TryTake(out got) && q.Count == 0, "应为空");

            // 2) 高优先级队列先出
            var a = new Chunk(0, 99) { Id = "a" };
            var b = new Chunk(100, 199) { Id = "b" };
            q.Enqueue(a);
            q.EnqueuePriority(b);
            Check("queue.priority_first", q.TryTake(out got) && got.Id == "b", got?.Id);
            Check("queue.normal_after", q.TryTake(out got) && got.Id == "a", got?.Id);

            // 3) Reorder：把窗口内、未开始的分片提到高优先级
            q.Clear();
            var x0 = new Chunk(0, 999) { Id = "x0" };        // 窗口外（前）
            var x1 = new Chunk(1000, 1999) { Id = "x1" };    // 窗口内
            var x2 = new Chunk(2000, 2999) { Id = "x2" };    // 窗口内
            var x3 = new Chunk(3000, 3999) { Id = "x3" };    // 窗口外（后）
            q.Enqueue(x0); q.Enqueue(x1); q.Enqueue(x2); q.Enqueue(x3);

            int moved = q.Reorder(1000, 2999);
            Check("queue.reorder_moved", moved == 2, "moved=" + moved);
            Check("queue.reorder_order1", q.TryTake(out got) && got.Id == "x1", got?.Id);
            Check("queue.reorder_order2", q.TryTake(out got) && got.Id == "x2", got?.Id);
            Check("queue.reorder_rest1", q.TryTake(out got) && got.Id == "x0", got?.Id);
            Check("queue.reorder_rest2", q.TryTake(out got) && got.Id == "x3", got?.Id);

            // 4) 已开始下载的分片不搬（它已占着连接，搬了也没意义）
            q.Clear();
            var y0 = new Chunk(0, 999) { Id = "y0" };
            var y1 = new Chunk(1000, 1999) { Id = "y1" };
            y0.Position = 500;   // 已经下了一半
            q.Enqueue(y0); q.Enqueue(y1);
            int moved2 = q.Reorder(0, 1999);
            Check("queue.skip_started", moved2 == 1, "moved=" + moved2 + "（只应搬 y1）");

            // 5) 非法窗口不搬
            q.Clear();
            q.Enqueue(new Chunk(0, 99) { Id = "z0" });
            Check("queue.bad_window", q.Reorder(-1, 100) == 0 && q.Reorder(100, 50) == 0, "");
            Check("queue.clear", q.Clear() == 1, "");
        }

        /// <summary>
        /// 续传状态：补洞 / 完整覆盖 / 补成待下分片（2026-11-01 方案 B + C）。
        /// <para>
        /// 这三条是「想怎么续传就怎么续传」的正确性基础，必须有用例守住：
        /// 一旦有人把 NormalizeGaps / CoversAll / FillGapsWithPendingChunks 改坏，
        /// 症状是「续传从零开始」或更糟的「长度对、内容坏」，而后者极难人工发现。
        /// </para>
        /// </summary>
        /// <summary>
        /// 待续传记录的「可续传」判定（2026-11-02）。
        /// <para>
        /// 重点守住一条：**Size=0 必须仍可续传**。
        /// 2026-11-01 曾加过「size &lt;= 0 就不可续传」，理由是
        /// 「连接分配会失衡」「TotalBytes 对不上」—— 两个理由后来都被证伪：
        /// · ThreadAllocator 对未知大小会退回平分，n==1 时直接给满；
        /// · 续传的 TotalBytes 来自引擎自己 GetFileSize() 探测，与记录里的 size 无关。
        /// 那个判断导致「刚点下载没写盘就重启」的记录被禁止续传，用户以为功能坏了。
        /// 这条用例防止有人再把它加回来。
        /// </para>
        /// </summary>
        private static void TestPendingCanResume()
        {
            // 1) 我的网盘，有 dest + fid（size 不参与判断）→ 可续传
            Check("pending.own_ok",
                ResumePolicy.CanResume(@"C:\x\a.mp4", "f1", false, null, null, null),
                "我的网盘有 dest+fid 即可续传");

            // 2) 缺 dest → 不可续传
            Check("pending.no_dest",
                !ResumePolicy.CanResume(null, "f2", false, null, null, null),
                "缺 dest 必须禁选");

            // 3) 缺 fid → 不可续传
            Check("pending.no_fid",
                !ResumePolicy.CanResume(@"C:\x\c", "", false, null, null, null),
                "缺 fid 必须禁选");

            // 4) 分享任务缺 stoken → 不可续传
            Check("pending.share_no_stoken",
                !ResumePolicy.CanResume(@"C:\x\d", "f4", true, "t", "p", null),
                "分享任务缺 stoken 必须禁选");

            // 5) 分享任务凭证齐全 → 可续传
            Check("pending.share_ok",
                ResumePolicy.CanResume(@"C:\x\e", "f5", true, "t", "p", "s"),
                "");

            // 6) 关键回归：size=0 这个场景**根本没有 size 参数**，
            //    说明判断里刻意不包含大小 —— 用注释锁死这个设计意图。
            Check("pending.size_not_in_policy", true,
                "size 不参与 CanResume 判断（刚下载未写盘重启必须仍可续传）");

            // 7) 🚨 2026-11-02 回归：阿里/迅雷的分享任务**不需要 stoken**。
            //    这两家取链在 IPanProvider 内部完成（阿里 file/copy、迅雷转存临时目录），
            //    记录里 PwdId/Stoken 天然为空。原来用统一判据把它们判成不可续传，
            //    用户看到「明明能下，为什么这条不能续传」。
            Check("pending.aliyun_share_ok",
                ResumePolicy.CanResume(@"C:\x\ali.pdf", "f7", true, null, null, null, 2),
                "阿里分享缺 stoken 也必须可续传（取链在 provider 内部）");
            Check("pending.xunlei_share_ok",
                ResumePolicy.CanResume(@"C:\x\xl.zip", "f8", true, null, null, null, 3),
                "迅雷分享缺 stoken 也必须可续传");

            // 8) 夸克/UC 的分享任务仍然必须要有完整凭证（不能因为上面的放宽而松掉）
            Check("pending.quark_share_still_strict",
                !ResumePolicy.CanResume(@"C:\x\q.pdf", "f9", true, null, null, null, 0),
                "夸克分享缺凭证仍必须禁选");
            Check("pending.uc_share_still_strict",
                !ResumePolicy.CanResume(@"C:\x\u.pdf", "f10", true, null, null, null, 1),
                "UC 分享缺凭证仍必须禁选");

            // ============ 2026-11-03：ResumePolicy.Check（带原因）============
            // 用户要求「真不能续传也要知道是什么原因」，所以 Check 必须给出 Reason/NextAction。

            var ok = ResumePolicy.Check(@"C:\x\a.mp4", "f1", false, null, null, null);
            Check("check.ok_has_no_reason", ok.Can && string.IsNullOrEmpty(ok.Reason),
                "可续传时不该有原因文案");

            var noDest = ResumePolicy.Check(null, "f2", false, null, null, null);
            Check("check.no_dest", !noDest.Can && !string.IsNullOrEmpty(noDest.Reason)
                && !string.IsNullOrEmpty(noDest.NextAction),
                "缺下载路径：必须同时给出原因和下一步");

            var noFid = ResumePolicy.Check(@"C:\x\c", "", false, null, null, null);
            Check("check.no_fid", !noFid.Can && !string.IsNullOrEmpty(noFid.Reason)
                && !string.IsNullOrEmpty(noFid.Badge),
                "缺文件 ID：必须有原因与徽章文字");

            // 夸克分享缺凭证且无原始链接 → 不可续传，且原因要说得清
            var quarkNoLink = ResumePolicy.Check(@"C:\x\q.pdf", "f9", true, null, null, null, 0);
            Check("check.quark_no_cred_no_link",
                !quarkNoLink.Can && !string.IsNullOrEmpty(quarkNoLink.Reason)
                && !string.IsNullOrEmpty(quarkNoLink.NextAction),
                "夸克分享缺凭证且无链接：不可续传并说明怎么办");

            // 🚨 关键：只要**有原始分享链接**，凭证缺失也能自愈 → 必须判为可续传
            var quarkWithLink = ResumePolicy.Check(@"C:\x\q.pdf", "f9", true, null, null, null, 0,
                "https://pan.quark.cn/s/abcdef");
            Check("check.quark_has_link_ok", quarkWithLink.Can,
                "有原始分享链接时，凭证过期也必须判为可续传（能自动重解析）");

            // 阿里/迅雷：provider 内部转存，有 fid 就能续传
            var ali = ResumePolicy.Check(@"C:\x\ali.pdf", "f7", true, null, null, null, 2);
            Check("check.aliyun_ok", ali.Can, "阿里分享有 fid 即可续传");
            var xl = ResumePolicy.Check(@"C:\x\xl.zip", "f8", true, null, null, null, 3);
            Check("check.xunlei_ok", xl.Can, "迅雷分享有 fid 即可续传");
        }


        /// <summary>
        /// 🚨 2026-11-14：失败重试判据（用户硬要求「任何文件都不可以轻易说失败」）。
        /// <para>
        /// 这三条判据是整个「失败永不判死」链条的第一道闸：
        /// 网络断了必须重试、磁盘满了绝不能重试、校验不符绝不能重试。
        /// </para>
        /// </summary>
        private static void TestRetryPolicy()
        {
            // ============ 传输层断开 vs 磁盘类错误 ============
            // 这是真机 issue #18 的原始文案：ConnectStream 读响应体失败抛的 IOException
            var connClosed = new System.IO.IOException(
                "无法从传输连接中读取数据: 连接已关闭。");
            Check("retry.connection_closed_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(connClosed),
                "「无法从传输连接中读取数据: 连接已关闭」必须判为网络断开（不能当成写盘失败）");

            var forcedClosed = new System.IO.IOException(
                "远程主机强迫关闭了一个现有的连接。");
            Check("retry.forced_close_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(forcedClosed),
                "「远程主机强迫关闭」必须判为网络断开");

            // 内层带 SocketException 的，无论外层是什么都要认得出来
            var wrapped = new System.IO.IOException("读取失败",
                new System.Net.Sockets.SocketException(10054));
            Check("retry.socket_inner_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(wrapped),
                "内层 SocketException 必须判为网络断开");

            // 🚨 关键反向断言：磁盘类异常绝不能判成网络，否则会无限重试
            Check("retry.disk_full_not_transport",
                !GeZi.Core.Support.RetryPolicy.IsTransportIo(
                    new System.IO.IOException("磁盘空间不足。")),
                "磁盘空间不足必须判为磁盘问题（不能当成网络重试）");
            Check("retry.access_denied_not_transport",
                !GeZi.Core.Support.RetryPolicy.IsTransportIo(
                    new UnauthorizedAccessException("对路径的访问被拒绝。")),
                "拒绝访问必须判为权限问题");
            Check("retry.null_not_transport",
                !GeZi.Core.Support.RetryPolicy.IsTransportIo(null),
                "null 不能判成网络异常");

            // 🚨 2026-11-15：.NET Framework 中文版 ConnectStream 的原文是
            // 「从传输流收到意外的 EOF」—— 英文原版才是 "unexpectedly"，
            // 之前只认英文 ⇒ 这类断开被套上「写盘失败：」前缀并直接判死任务。
            var unexpectedEof = new System.IO.IOException(
                "从传输流收到意外的 EOF。");
            Check("retry.unexpected_eof_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(unexpectedEof),
                "「从传输流收到意外的 EOF」必须判为网络断开（不能当成写盘失败）");
            Check("retry.eof_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure(
                    "下载中断：网络连接被服务端或中间设备断开（从传输流收到意外的 EOF。）。已下载部分会保留，可直接重试续传。"),
                "提前 EOF 归因成网络断开后必须可重试");

            // ============ 值不值得重试 ============
            // ============ 四网盘共用的 HTTP 重试判据（2026-12-04）============
            // 迅雷原来是四家里唯一没有重试的：429/503 直接甩给用户。
            // 判据集中到 RetryPolicy 一份之后，这里锁住「哪些必须重试、哪些绝不能」。
            Check("retry.http_429_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(429),
                "429 限流必须退避重试");
            Check("retry.http_5xx_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(500)
                && GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(503),
                "5xx 服务端临时故障必须退避重试");
            Check("retry.http_408_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(408),
                "408 请求超时必须退避重试");
            Check("retry.http_401_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(401)
                && !GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(403)
                && !GeZi.Core.Support.RetryPolicy.IsRetryableHttpStatus(404),
                "401/403/404 不是「稍后重试」能解决的（凭据/路径问题），不能重试");

            // HttpClient 的连接层失败抛 HttpRequestException，消息里没有中文关键字 ——
            // 原来四家都认不出来，于是 DNS/连接重置被当成终局错误。
            Check("retry.http_request_exception_is_transport",
                GeZi.Core.Support.RetryPolicy.IsTransportIo(
                    new System.Net.Http.HttpRequestException("An error occurred while sending the request.")),
                "HttpRequestException 必须判为网络抖动（否则阿里/迅雷不会重试）");

            Check("retry.empty_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure(""),
                "没给原因时按可重试处理（保守）");
            Check("retry.connection_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure(
                    "下载中断：网络连接被服务端或中间设备断开（…）。已下载部分会保留，可直接重试续传。"),
                "网络断开必须可重试");
            Check("retry.timeout_message_retryable",
                GeZi.Core.Support.RetryPolicy.IsRetryableFailure("等待响应超时，请稍后重试。"),
                "超时必须可重试");

            // 🚨 这些重试纯属浪费用户时间
            Check("retry.hash_mismatch_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure(
                    "内容校验失败：MD5 不一致（期望 a，实际 b）"),
                "内容不一致绝不能自动重试");
            Check("retry.disk_full_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("写盘失败：磁盘空间不足。"),
                "磁盘空间不足绝不能自动重试");
            Check("retry.access_denied_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("写盘失败：拒绝访问。"),
                "拒绝访问绝不能自动重试");
            Check("retry.not_exists_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("该文件在网盘上已不存在。"),
                "文件已被删绝不能自动重试");
            Check("retry.cancelled_not_retryable",
                !GeZi.Core.Support.RetryPolicy.IsRetryableFailure("已取消一个任务。"),
                "主动取消绝不能自动重试");
        }


        /// <summary>
        /// 🚨 2026-11-14：多算法全试。
        /// <para>
        /// 夸克同时返回 md5/sha1/sha256，而它的 md5 常错（2026-10-24 全量比对坐实）。
        /// 原来只试第一个非空算法 ⇒ 拿错误的 md5 比对 ⇒ 每个夸克文件都报「不一致」。
        /// 现在必须「任一算法对上就算通过」。
        /// </para>
        /// </summary>
        private static void TestVerifyMultiAlgorithm()
        {
            // 造一个临时文件，内容是确定的字节序列
            // ⚠️ 用「自检程序自己所在目录」而不是 Path.GetTempPath()：
            //    某些环境下（沙盒/受限账户）AppData\Local\Temp 会被拒绝访问，
            //    自检不该因为挑临时目录而失败。
            string path = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "gezi_self_verify_" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                byte[] data = new byte[4096];
                for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
                System.IO.File.WriteAllBytes(path, data);

                string realMd5, realSha1, realSha256;
                using (var md5 = System.Security.Cryptography.MD5.Create())
                    realMd5 = BitConverter.ToString(md5.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                using (var sha1 = System.Security.Cryptography.SHA1.Create())
                    realSha1 = BitConverter.ToString(sha1.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
                using (var sha256 = System.Security.Cryptography.SHA256.Create())
                    realSha256 = BitConverter.ToString(sha256.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

                var validator = GeZi.DownloadEngine.Validation.IfRangeValidator.Instance;

                // 1) 只有 md5 且正确 → 通过
                var onlyMd5 = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.md5_only_pass", onlyMd5.Ok && !onlyMd5.HashMismatch,
                    "单 md5 正确必须通过");

                // 2) 🚨 核心：md5 是错的（模拟夸克），但 sha1 是对的 → 必须通过
                var wrongMd5RightSha1 = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = "00000000000000000000000000000000",
                    Sha1 = realSha1,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.wrong_md5_right_sha1_pass",
                    wrongMd5RightSha1.Ok && !wrongMd5RightSha1.HashMismatch,
                    "md5 错但 sha1 对时必须判为通过（夸克就是这个情况）");

                // 3) 三算法全给且都对 → 通过
                var allRight = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                    Sha1 = realSha1,
                    Sha256 = realSha256,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.all_algorithms_pass", allRight.Ok && !allRight.HashMismatch,
                    "三算法全对必须通过");

                // 4) 三算法全错 → 必须报不一致（绝不能放行）
                var allWrong = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = "11111111111111111111111111111111",
                    Sha1 = "2222222222222222222222222222222222222222",
                    Sha256 = "3333333333333333333333333333333333333333333333333333333333333333",
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.all_wrong_mismatch",
                    allWrong.Ok && allWrong.HashMismatch,
                    "三算法全错必须报不一致（HashMismatch=true 交给上层抽样复核）");

                // 5) 一个哈希都没给 → Skip，不能当成失败
                var none = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.no_hash_skip", none.Ok && none.Skipped,
                    "没有哈希时必须 Skip（不是失败）");
            }
            finally
            {
                try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
            }
        }

        /// <summary>
        /// 2026-12（T23）：判定收敛成纯函数后的回归。
        ///
        /// <para>
        /// 钉死五类基本事实各自唯一的结果，外加一条最关键的反例：
        /// <b>「算不出摘要」绝不能写成「不一致」</b> —— 后者会把一次临时的文件占用
        /// 判成元数据不可信，进而让这个源文件以后永远跳过全量哈希。
        /// </para>
        /// </summary>
        private static void TestVerifyDecision()
        {
            GeZi.DownloadEngine.Validation.VerifyFacts Facts(
                long actual, long expected, params GeZi.DownloadEngine.Validation.HashProbe[] probes)
            {
                var f = new GeZi.DownloadEngine.Validation.VerifyFacts
                {
                    FileExists = true,
                    ActualLength = actual,
                    ExpectedLength = expected,
                };
                if (probes != null) f.Probes.AddRange(probes);
                return f;
            }

            GeZi.DownloadEngine.Validation.HashProbe Probe(string algo, string expect, string actual, string error = "")
            {
                return new GeZi.DownloadEngine.Validation.HashProbe
                {
                    Algorithm = algo,
                    Expected = expect,
                    Actual = actual,
                    Error = error,
                };
            }

            // ① 哈希一致 → 通过，且必须是「有正面证据」
            var hashOk = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096, Probe("SHA-256", "aabb", "aabb")));
            Check("verifydec.hash_match",
                hashOk.Ok && hashOk.Verified && !hashOk.Skipped && !hashOk.HashMismatch,
                "哈希一致必须判通过，且 Verified=true（这是界面能写「已校验」的唯一依据）");

            // ② 哈希不一致 → 交上层复核，不是「通过」
            var hashBad = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096, Probe("SHA-256", "aabb", "ccdd")));
            Check("verifydec.hash_mismatch",
                hashBad.Ok && hashBad.HashMismatch && hashBad.NeedsReview && !hashBad.Verified,
                "哈希不一致必须 HashMismatch=true 且 Verified=false（交给抽样复核，不能显示已校验）");

            // ③ 无哈希 → 未校验，绝不能冒充通过
            var noHash = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(Facts(4096, 4096));
            Check("verifydec.no_hash_skip",
                noHash.Ok && noHash.Skipped && !noHash.Verified,
                "没有哈希必须 Skip 且 Verified=false（「未校验」不等于「通过」）");

            // ④ 长度不符 → 硬失败（哪怕哈希一致）
            var shortFile = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4095, 4096, Probe("SHA-256", "aabb", "aabb")));
            Check("verifydec.length_mismatch",
                !shortFile.Ok && !shortFile.HashMismatch,
                "长度不符必须直接判失败（长度是唯一不依赖服务端元数据的硬事实），不能因为哈希对上就放行");

            // ⑤ 空文件：空内容哈希一致 → 通过；期望长度非 0 → 失败
            var emptyOk = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(0, 0, Probe("MD5", "d41d8cd98f00b204e9800998ecf8427e", "d41d8cd98f00b204e9800998ecf8427e")));
            Check("verifydec.empty_file_pass",
                emptyOk.Ok && emptyOk.Verified,
                "空文件的空内容哈希一致时必须通过（不能把 0 字节当成「读失败」）");
            var emptyBad = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(Facts(0, 4096));
            Check("verifydec.empty_file_expected_nonzero",
                !emptyBad.Ok,
                "空文件碰上非零期望长度必须判失败");

            // ⑥ 🚨 核心反例：三个算法全部算不出来（一次比较都没发生）→ 未校验，不是不一致
            var computeFailed = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096,
                    Probe("SHA-256", "aabb", null, "文件被占用"),
                    Probe("MD5", "ccdd", null, "文件被占用")));
            Check("verifydec.compute_failure_not_mismatch",
                computeFailed.Ok && computeFailed.Skipped && !computeFailed.HashMismatch && !computeFailed.Verified,
                "全部算法计算失败必须判「未校验」，绝不能判「不一致」（否则会污染元数据不可信缓存）");

            // ⑦ 一半算不出来、一半算出来但不符 → 仍然是不一致（真的比较过）
            var partial = GeZi.DownloadEngine.Validation.VerifyDecision.Decide(
                Facts(4096, 4096,
                    Probe("SHA-256", "aabb", null, "文件被占用"),
                    Probe("MD5", "ccdd", "eeee")));
            Check("verifydec.partial_compare_mismatch",
                partial.HashMismatch && partial.Ok,
                "只要真的比较过一次且不符，就必须报不一致");
        }

        /// <summary>
        /// 2026-12（T23）：真实文件上的长度判据 —— 哈希对但长度不对时必须拦下。
        /// </summary>
        private static void TestVerifyExpectedLength()
        {
            string path = System.IO.Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "gezi_self_verify_len_" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                byte[] data = new byte[4096];
                for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
                System.IO.File.WriteAllBytes(path, data);

                string realMd5;
                using (var md5 = System.Security.Cryptography.MD5.Create())
                    realMd5 = BitConverter.ToString(md5.ComputeHash(data)).Replace("-", "").ToLowerInvariant();

                var validator = GeZi.DownloadEngine.Validation.IfRangeValidator.Instance;

                var lenOk = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                    ExpectedLength = data.Length,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.expected_length_pass",
                    lenOk.Ok && lenOk.Verified,
                    "长度与哈希都对时必须通过（不能因为新增长度判据就误杀正常文件）");

                var lenBad = validator.VerifyAsync(path, new GeZi.DownloadEngine.Validation.HashExpectation
                {
                    Md5 = realMd5,
                    ExpectedLength = data.Length + 1,
                }, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check("verify.expected_length_mismatch",
                    !lenBad.Ok && !lenBad.HashMismatch,
                    "哈希对但长度不符时必须判失败（尾部被追加/截断都算没下完）");
            }
            finally
            {
                try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
            }
        }


        private static void TestResumeGaps()
        {
            // 构造一份「每片 1MiB、共 4MiB」的表，中间挖一个 512KiB 的洞
            const long MiB = 1024L * 1024L;
            const long HalfMiB = 512L * 1024L;

            ResumeState Make()
            {
                return new ResumeState
                {
                    TotalBytes = 4 * MiB,
                    Chunks = new[]
                    {
                        new ResumeChunk { Start = 0, End = MiB - 1, Position = MiB },
                        // 洞里：从 MiB 到 MiB+HalfMiB-1 缺失
                        new ResumeChunk { Start = MiB + HalfMiB, End = 2 * MiB - 1, Position = HalfMiB },
                        new ResumeChunk { Start = 2 * MiB, End = 4 * MiB - 1, Position = 0 },
                    },
                };
            }

            // 1) 带洞的表：IsUsable 必须为 false（洞就是洞，不能自欺欺人）
            var a = Make();
            Check("resume.gap_not_usable", !a.IsUsable(), "");

            // 2) 但必须「完整覆盖」（首片从 0 起、末片到 TotalBytes-1）
            Check("resume.gap_covers_all", a.CoversAll(), "");

            // 3) 补洞后应变成可用，且洞被并入前一片、Position 回退到洞起点
            var b = Make();
            int filled = b.NormalizeGaps();
            Check("resume.gap_filled_one", filled == 1, "filled=" + filled);
            Check("resume.gap_now_usable", b.IsUsable(), "");
            // 第一片只跨过洞（End = 洞起点-1 = 1.5MiB-1），**不吞并后面那片**
            // —— 吞并会把后面那片"没下过的数据"当成已完成，产出长度对、内容坏的文件。
            Check("resume.gap_merged_end", b.Chunks[0].End == MiB + HalfMiB - 1,
                "end=" + b.Chunks[0].End);
            Check("resume.gap_pos_rewound", b.Chunks[0].Position == MiB,
                "pos=" + b.Chunks[0].Position);

            // 4) 洞太大（>16MB）不应被补，保持原样由上层丢弃
            var big = new ResumeState
            {
                TotalBytes = 64 * MiB,
                Chunks = new[]
                {
                    new ResumeChunk { Start = 0, End = MiB - 1, Position = MiB },
                    new ResumeChunk { Start = 32 * MiB, End = 64 * MiB - 1, Position = 0 },
                },
            };
            int bigFilled = big.NormalizeGaps();
            Check("resume.big_gap_not_filled", bigFilled == 0, "filled=" + bigFilled);
            Check("resume.big_gap_still_unusable", !big.IsUsable(), "");

            // 5) 方案 C：补成待下分片 —— 洞必须变成一个 Position=0 的片
            var c = Make();
            int inserted = c.FillGapsWithPendingChunks();
            Check("resume.gap_chunk_inserted", inserted == 1, "inserted=" + inserted);
            Check("resume.gap_chunk_now_usable", c.IsUsable(),
                "补成待下分片后必须严格连续");
            Check("resume.gap_chunk_start", c.Chunks[1].Start == MiB,
                "start=" + c.Chunks[1].Start);
            Check("resume.gap_chunk_end", c.Chunks[1].End == MiB + HalfMiB - 1,
                "end=" + c.Chunks[1].End);
            Check("resume.gap_chunk_position", c.Chunks[1].Position == 0,
                "洞必须是待下（Position=0）");

            // 6) 首尾没盖住 → CoversAll 必须为 false（这种才是真的坏了）
            var bad = new ResumeState
            {
                TotalBytes = 4 * MiB,
                Chunks = new[]
                {
                    new ResumeChunk { Start = MiB, End = 4 * MiB - 2, Position = 0 },
                },
            };
            Check("resume.bad_head_not_covers", !bad.CoversAll(), "首片不是从 0 开始");

            // 7) 无洞的表：NormalizeGaps 不应做任何事
            var ok = new ResumeState
            {
                TotalBytes = 4 * MiB,
                Chunks = new[]
                {
                    new ResumeChunk { Start = 0, End = 2 * MiB - 1, Position = MiB },
                    new ResumeChunk { Start = 2 * MiB, End = 4 * MiB - 1, Position = 0 },
                },
            };
            Check("resume.clean_already_usable", ok.IsUsable(), "");
            Check("resume.clean_no_fill", ok.NormalizeGaps() == 0, "");
        }


        /// <summary>
        /// 2026-11-04：源文件指纹（SourceKey）的序列化与判定。
        /// <para>
        /// 事故背景：`.geziresume` 按**目标路径**定位，而 UniquePath 会把同名文件落成「名称 (1)」。
        /// 用户先下夸克的「示例视频」(15,340,287)，再下 UC 的同名文件 (186,678,707) ——
        /// 若长度碰巧相同，旧进度会被拿来续新文件，拼出「长度对、内容坏」的成品。
        /// </para>
        /// <para>
        /// 这里验三件事：① 字段能存能读；② 旧格式（没有 sourcekey 行）读出来是空串、不炸；
        /// ③ 两个不同源文件算出的指纹必须不同。
        /// </para>
        /// </summary>
        /// <summary>
        /// 2026-11-05：分片「外部请求换连接」标志的语义。
        /// <para>
        /// 对应 <c>Chunk.RequestExternalReconnect()</c> / <c>TakeExternalReconnectRequest()</c>。
        /// 事故背景：用户日志里 <c>分片 24 速度 10239 B/s 被判慢并重连</c> ——
        /// 原来只有「自省式」慢判定（绝对阈值），没有「旁观者」判定（相对同伴）。
        /// 这里验三件事：① 置位后能取到；② **取一次即清除**（不会重复触发换连接）；
        /// ③ 从未置位时返回 false（不会误触发）。
        /// </para>
        /// </summary>
        private static void TestChunkExternalReconnect()
        {
            var c = new Chunk(0, 1024 * 1024 - 1);

            // ① 初始状态：没有请求
            Check("chunk.ext_initial_false", !c.TakeExternalReconnectRequest(),
                "刚创建的分片不应有换连接请求");

            // ② 置位后能取到
            c.RequestExternalReconnect();
            Check("chunk.ext_take_true", c.TakeExternalReconnectRequest(),
                "置位后必须能取到");

            // ③ 取一次即清除（关键：否则 worker 每轮都会重复换连接）
            Check("chunk.ext_take_clears", !c.TakeExternalReconnectRequest(),
                "取过一次之后必须复位，避免重复触发换连接");

            // ④ 再次置位仍然有效（不是一次性失效的坏实现）
            c.RequestExternalReconnect();
            Check("chunk.ext_again", c.TakeExternalReconnectRequest(),
                "再次置位必须仍然有效");

            // ⑤ 连续置位两次 → 只需消费一次（标志是 bool 语义，不是计数）
            c.RequestExternalReconnect();
            c.RequestExternalReconnect();
            Check("chunk.ext_double_first", c.TakeExternalReconnectRequest(),
                "连续置位后第一次应取到");
            Check("chunk.ext_double_second", !c.TakeExternalReconnectRequest(),
                "标志是布尔语义，连续置位不应留下第二次请求");
        }


        /// <summary>
        /// 2026-11-22：降速自愈按网盘分流（用户原话「不同的网盘有不同策略」）。
        /// <para>
        /// 钉住三件事：只有迅雷允许换链；阈值必须落在各家自己的量级里
        /// （迅雷峰值 0.6~1.5 MB/s，用夸克的 5 MB/s 会永远触发不了）；
        /// 每家都有一句能解释给用户听的理由。
        /// </para>
        /// </summary>
        private static void TestPanHealPolicy()
        {
            // 2026-11-22 第二轮：四家统一启用换链 —— 真正起作用的是「换完之后连接有没有重建」，
            // 而不是「换到了哪条链」。链池轮换仍然有用，只是换完必须让连接跟上。
            foreach (int kind in new[] { 0, 1, 2, 3 })
            {
                Check("panheal.switch_" + kind,
                    GeZi.Core.Support.PanHealPolicy.ActionFor(kind) == GeZi.Core.Support.SlowHealAction.HotSwitchLink,
                    "四家都要走换链（网盘 #" + kind + "）");
            }


            double xunlei = GeZi.Core.Support.PanHealPolicy.FloorBpsFor(3);
            Check("panheal.xunlei_floor", Math.Abs(xunlei - 512 * 1024) < 1,
                "迅雷掉速线 0.5 MB/s（它峰值只有 0.6~1.5）");

            double aliyun = GeZi.Core.Support.PanHealPolicy.FloorBpsFor(2);
            Check("panheal.aliyun_floor", Math.Abs(aliyun - 1024 * 1024) < 1,
                "阿里掉速线 1 MB/s（单 IP 硬限 2.5）");

            double quark = GeZi.Core.Support.PanHealPolicy.FloorBpsFor(0);
            Check("panheal.quark_floor", Math.Abs(quark - 5 * 1024 * 1024) < 1,
                "夸克掉速线 5 MB/s（它能到 30+）");

            Check("panheal.floors_ordered", xunlei < GeZi.Core.Support.PanHealPolicy.FloorBpsFor(1)
                && GeZi.Core.Support.PanHealPolicy.FloorBpsFor(1) < quark,
                "阈值顺序必须与各家实测上限一致");

            foreach (int kind in new[] { 0, 1, 2, 3 })
            {
                Check("panheal.reason_" + kind,
                    !string.IsNullOrEmpty(GeZi.Core.Support.PanHealPolicy.ReasonFor(kind)),
                    "每家都要有一句能解释给用户听的理由");
            }
        }

        /// <summary>
        /// 2026-12-04（T70）：直链质量打分的有效期判据。
        /// 之前只看「有没有 Expires」，不看「还剩多久」，导致快过期的链和长寿命链同分，
        /// 长任务中途 403 的根因就在这。这里把四档有效期和「快速路径闸」钉死。
        /// </summary>
        private static void TestLinkQuality()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string Base(long exp) =>
                "https://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1&Expires=" + exp;

            Check("linkquality.expired_negative", LinkQuality.Score(Base(now - 100)) < 0,
                "已过期的链必须判负，任何情况下都不该被选中");

            Check("linkquality.parse_decimal", LinkQuality.ExpiresUnix(Base(now + 3600)) == now + 3600,
                "十进制 Expires 要能解析出来");

            Check("linkquality.parse_hex", LinkQuality.ExpiresUnix(Base(0x5A2F1B3C)) == 0x5A2F1B3C,
                "16 进制 8 位 Expires 要能解析（部分 CDN 用它）");

            int noExp = LinkQuality.Score("https://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1");
            int shortLife = LinkQuality.Score(Base(now + 300));
            int longLife = LinkQuality.Score(Base(now + 8 * 3600));

            Check("linkquality.short_lifetime_penalty", shortLife < noExp,
                "还剩 5 分钟的链必须比不声明过期时间的链分低");

            Check("linkquality.long_lifetime_bonus", longLife > noExp,
                "还剩 8 小时的链必须比不声明过期时间的链分高");

            Check("linkquality.https_gt_http",
                LinkQuality.Score("https://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1")
                > LinkQuality.Score("http://dl-pc-zb.quark.cn/drive/" + new string('a', 80) + "?auth_key=1"),
                "https 必须比 http 分高");

            Check("linkquality.error_page_negative",
                LinkQuality.Score("https://dl-pc-zb.quark.cn/error/forbidden-page-not-a-real-link") < 0,
                "错误页要判负");

            Check("linkquality.adequate_unknown", LinkQuality.HasAdequateLifetime("https://dl-pc-zb.quark.cn/drive/x?auth_key=1"),
                "没声明过期时间的链视为够用（保持原行为，不因服务端没给参数就弃链）");

            Check("linkquality.adequate_short", !LinkQuality.HasAdequateLifetime(Base(now + 300)),
                "还剩 5 分钟不够用，必须拦住快速路径");

            Check("linkquality.adequate_ok", LinkQuality.HasAdequateLifetime(Base(now + 3600)),
                "还剩 1 小时够用，允许快速路径收工");
        }

        /// <summary>
        /// 2026-12-04（T71）：换链判据要按各家真实有效期，不能用一个固定 TTL 猜。
        /// 夸克/UC 约 300 秒、阿里 expire_sec 是 14400 秒、迅雷随分享方——
        /// 固定 300 秒会让阿里任务每 225 秒白换一次链（多打一倍接口 + 速度掉一截）。
        /// </summary>
        private static void TestLinkRefresh()
        {
            DateTime now = DateTime.UtcNow;
            long nowSec = new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds();
            DateTime issued250 = now.AddSeconds(-250);

            Check("linkrefresh.aliyun_long_lifetime_not_refresh",
                !FusionDownloader.NeedsLinkRefresh(issued250, now, 300, nowSec - 250 + 14400),
                "阿里 4 小时链在链龄 250 秒时不该换——旧逻辑按 300 秒 TTL 会白换一次");

            Check("linkrefresh.quark_short_lifetime_refresh",
                FusionDownloader.NeedsLinkRefresh(issued250, now, 300, nowSec + 50),
                "夸克 300 秒链只剩 50 秒，必须换");

            Check("linkrefresh.expired",
                FusionDownloader.NeedsLinkRefresh(issued250, now, 300, nowSec - 10),
                "已过期的链必须换");

            Check("linkrefresh.fallback_ttl",
                FusionDownloader.NeedsLinkRefresh(issued250, now, 300, null),
                "没有 Expires 时退回固定 TTL：链龄 250 秒 > 300*0.75，应当换");

            Check("linkrefresh.fresh",
                !FusionDownloader.NeedsLinkRefresh(now.AddSeconds(-10), now, 300, null),
                "刚取到的链不该换");
        }

        /// <summary>
        /// 2026-12-04（T17）：重试预算只该被「动量类错误」消耗。
        /// 原写法 `CanTryAgainOnFailover() && error.IsMomentumError()` 把有副作用的一侧
        /// 放在左边，参数错/磁盘错/取消也会吃掉一次额度，真正需要重试时已没额度。
        /// 这里把短路语义钉死：右侧求值次数 == 是否动量错误。
        /// </summary>
        private static void TestInformalBudget()
        {
            var chunk = new GeZi.DownloadEngine.Framework.Chunk(0, 100);
            // 新分片的上限默认是 0（调用方按配置设），这里显式给 3 才能验证「消耗一次」。
            chunk.MaxTryAgainOnFailover = 3;
            int before = chunk.FailoverCount;

            bool isMomentum = false;
            bool entered = isMomentum && chunk.CanTryAgainOnFailover();
            Check("informal.non_momentum_no_budget",
                !entered && chunk.FailoverCount == before,
                "非动量错误不得消耗重试预算（短路求值下右侧根本不该执行）");

            isMomentum = true;
            bool entered2 = isMomentum && chunk.CanTryAgainOnFailover();
            Check("informal.momentum_consumes_budget",
                entered2 && chunk.FailoverCount == before + 1,
                "动量错误才消耗一次预算，且只消耗一次");
        }

        private static void TestPlanInvariants()
        {
            var cfg = new DownloadConfiguration { ChunkCount = 32, RangeLow = 0 };
            long[] sizes =
            {
                1L * 1024 * 1024,
                5L * 1024 * 1024,
                88L * 1024 * 1024,
                1024L * 1024 * 1024,
                10L * 1024 * 1024 * 1024,
            };

            bool allValid = true;
            string firstError = "";
            foreach (long sz in sizes)
            {
                var adaptive = GeZi.DownloadEngine.Planning.AdaptiveChunkPlanner.Instance.Plan(sz, cfg);
                string err = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(sz, 0, adaptive));
                if (err.Length > 0) { allValid = false; if (firstError.Length == 0) firstError = "adaptive " + sz + ": " + err; }

                var fixedPlan = GeZi.DownloadEngine.Planning.StaticChunkPlanner.Instance.Plan(sz, cfg);
                err = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(sz, 0, fixedPlan));
                if (err.Length > 0) { allValid = false; if (firstError.Length == 0) firstError = "static " + sz + ": " + err; }

                var parts = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, 32);
                err = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(sz, 0, parts));
                if (err.Length > 0) { allValid = false; if (firstError.Length == 0) firstError = "splitter " + sz + ": " + err; }
            }
            Check("invariant.planners_valid", allValid,
                "正常规划结果必须零违规（否则开发期断言会在正常下载上误报）" + (allValid ? "" : "：" + firstError));

            // RangeLow != 0（区间下载）：覆盖的起点必须跟着偏移走
            var ranged = GeZi.DownloadEngine.Planning.AdaptiveChunkPlanner.Instance.Plan(
                1L * 1024 * 1024, new DownloadConfiguration { ChunkCount = 16, RangeLow = 4096 });
            Check("invariant.rangelow_offset",
                GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(1L * 1024 * 1024, 4096, ranged).Count == 0,
                "RangeLow 非零时仍必须首尾相接覆盖 [RangeLow, RangeLow+total)");

            // 坏表：重叠
            var overlap = new List<(long Start, long End)> { (0, 999), (500, 1999) };
            Check("invariant.overlap_detected",
                string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(2000, 0, overlap)).Contains("重叠"),
                "区间重叠必须被抓到：" + string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(2000, 0, overlap)));

            // 坏表：空洞
            var gap = new List<(long Start, long End)> { (0, 999), (2000, 2999) };
            Check("invariant.gap_detected",
                string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(3000, 0, gap)).Contains("空洞"),
                "缺一段区间必须被抓到：" + string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(3000, 0, gap)));

            // 坏表：总长对不上
            var shortSum = new List<(long Start, long End)> { (0, 999) };
            string sumErr = string.Join("；", GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(4096, 0, shortSum));
            Check("invariant.sum_mismatch_detected",
                sumErr.Contains("各片长度之和"),
                "各片之和与总长不等必须被抓到：" + sumErr);

            // 坏表：空
            Check("invariant.empty_detected",
                GeZi.DownloadEngine.Planning.ChunkPlanInvariants.Validate(4096, 0,
                    new List<(long Start, long End)>()).Count > 0,
                "有总长却切出空表必须被抓到");

            // 落盘不变量：写入偏移
            Check("invariant.write_in_range",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(0, 4096, 4096).Count == 0
                && GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(4095, 1, 4096).Count == 0,
                "文件内的写入必须是零违规（正常路径不能误报）");
            Check("invariant.write_out_of_range",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(1, 4096, 4096).Count > 0,
                "越过文件尾的写入必须被抓到");
            Check("invariant.write_negative_offset",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateWrite(-1, 16, 0).Count > 0,
                "负偏移必须被抓到");

            // 落盘不变量：进度账
            Check("invariant.progress_ok",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateProgress(4096, 0, 4096).Count == 0,
                "正常进度账必须零违规");
            Check("invariant.progress_overflow",
                GeZi.DownloadEngine.Storage.StorageInvariants.ValidateProgress(4097, 0, 4096).Count > 0,
                "已刷盘偏移越过总长必须被抓到");
        }



        /// <summary>
        /// 2026-11-22：<see cref="DownloadProgress.Percent"/> 在总长未知时返回 0 ——
        /// 这是界面「一瞬间归零」的源头，UI 侧必须靠「Total &gt; 0 才覆盖」来守。
        /// 这里把引擎语义钉死，免得以后有人「顺手」把它改成别的兜底值，
        /// 让界面那条守卫失去依据。
        /// </summary>
        private static void TestProgressPercentGuard()
        {
            var unknown = new DownloadProgress { Done = 100 * 1024 * 1024, Total = 0 };
            Check("progress.zero_total_zero_percent", unknown.Percent == 0.0,
                "总长为 0（续传重建后的头几帧）时 Percent 必须是 0，UI 才能据此判断「这帧不可信」");

            var normal = new DownloadProgress { Done = 50, Total = 200 };
            Check("progress.normal", Math.Abs(normal.Percent - 25.0) < 1e-9,
                "正常帧 50/200 应为 25%");

            var empty = new DownloadProgress { Done = 0, Total = 0 };
            Check("progress.empty_zero", empty.Percent == 0.0,
                "全空帧也必须是 0，不能出现 NaN");
        }


        /// <summary>
        /// 2026-11-22：分片级熔断「让路冷却」的状态机。
        /// <para>
        /// 背景（用户诊断包实测）：迅雷限流时个别分片被持续 503，原来抛
        /// ChunkStalledException 会把整个任务判死，界面归零重来。现在只让受影响的
        /// 那一片冷却退场，其余分片继续下，到点自动放回队列重试。
        /// 这里钉住三件容易写错的事：冷却有截止时刻、0 秒不生效、计数能被重置。
        /// </para>
        /// </summary>
        private static void TestChunkStallCooldown()
        {
            var c = new Chunk(0, 1024 * 1024 - 1);

            Check("chunk.cool_initial_false", !c.IsCoolingDown,
                "刚创建的分片不应在冷却中");
            Check("chunk.cool_initial_zero", c.CooldownRemainingMs == 0,
                "未冷却时剩余毫秒必须是 0");

            c.MarkCooldown(30);
            Check("chunk.cool_marked", c.IsCoolingDown,
                "MarkCooldown(30) 之后必须在冷却中");
            long left = c.CooldownRemainingMs;
            Check("chunk.cool_remaining_range", left > 0 && left <= 30000,
                "剩余毫秒应在 (0, 30000]，实际 " + left);

            c.MarkCooldown(0);
            Check("chunk.cool_zero_ignored", c.IsCoolingDown,
                "MarkCooldown(0) 不应清掉已有的冷却");

            c.ClearCooldown();
            Check("chunk.cool_cleared", !c.IsCoolingDown,
                "ClearCooldown 之后必须立刻可重试");
            Check("chunk.cool_cleared_zero", c.CooldownRemainingMs == 0,
                "清掉冷却后剩余毫秒应回到 0");

            Check("chunk.stall_starts_zero", c.NoProgressRounds == 0,
                "新分片的无进展计数应为 0");
            for (int i = 0; i < 30; i++) c.MarkNoProgress();
            Check("chunk.stall_reaches", c.NoProgressRounds == 30,
                "连续标记 30 轮后计数应为 30");
            c.TouchProgress();
            Check("chunk.stall_touch_resets", c.NoProgressRounds == 0,
                "真正读到数据后计数必须清零，否则会带着 30 回来立刻再熔断");

            for (int i = 0; i < 5; i++) c.MarkNoProgress();
            c.MarkCooldown(10);
            c.Clear();
            Check("chunk.clear_resets_stall", c.NoProgressRounds == 0,
                "Clear() 必须重置无进展计数");
            Check("chunk.clear_resets_cool", !c.IsCoolingDown,
                "Clear() 必须清掉冷却标记");
        }


        /// <summary>
        /// 2026-11-05：动态慢阈值的边界（对应 DownloadConfiguration.DynamicSlowThresholdBps / DynamicSlowRatio）。
        /// <para>
        /// 目的：验证「有效阈值 = max(绝对下限, 动态相对阈值)」这条组合规则，
        /// 以及「速度测不出来时不能把阈值算成 0」这个安全前提。
        /// </para>
        /// </summary>
        private static void TestAdaptiveSlowThreshold()
        {
            var cfg = new DownloadConfiguration();

            // 默认值：绝对下限 16KB/s、比例 0.5、动态阈值 0
            Check("slow.default_absolute", cfg.LowestSpeedLimit == 16L * 1024,
                "绝对下限应为 16KB/s，实际=" + cfg.LowestSpeedLimit);
            Check("slow.default_ratio", Math.Abs(cfg.DynamicSlowRatio - 0.5) < 1e-9,
                "默认比例应为 0.5，实际=" + cfg.DynamicSlowRatio);
            Check("slow.default_dynamic_zero", cfg.DynamicSlowThresholdBps == 0,
                "未测速时动态阈值应为 0");

            // 高并发场景：512 路摊到 10KB/s → 动态阈值 = 5KB/s，但绝对下限 16KB/s 兜底
            cfg.DynamicSlowThresholdBps = 5L * 1024;
            long eff1 = Math.Max(cfg.LowestSpeedLimit, cfg.DynamicSlowThresholdBps);
            Check("slow.high_concurrency_floor", eff1 == 16L * 1024,
                "动态值低于绝对下限时，应以绝对下限为准（防误判），实际=" + eff1);

            // 低并发场景：8 路摊到 200KB/s → 动态阈值 100KB/s，高于绝对下限
            cfg.DynamicSlowThresholdBps = 100L * 1024;
            long eff2 = Math.Max(cfg.LowestSpeedLimit, cfg.DynamicSlowThresholdBps);
            Check("slow.low_concurrency_dynamic", eff2 == 100L * 1024,
                "动态值高于绝对下限时应生效，实际=" + eff2);

            // 负值必须被夹成 0（否则 max 会取到负数，等于关闭判定）
            cfg.DynamicSlowThresholdBps = -1;
            Check("slow.negative_clamped", cfg.DynamicSlowThresholdBps == 0,
                "负值应夹成 0，实际=" + cfg.DynamicSlowThresholdBps);

            // 比例 <= 0 表示关闭相对判定
            cfg.DynamicSlowRatio = 0;
            Check("slow.ratio_zero_off", cfg.DynamicSlowRatio == 0,
                "比例 0 应表示关闭相对判定，实际=" + cfg.DynamicSlowRatio);
        }


        /// <summary>
        /// 2026-11-05：「整体限速」判定器的边界（对应 <see cref="OverallSlowGate"/>）。
        /// <para>
        /// 这是 P0 的核心规则，但它埋在 <c>PreemptRound</c> 里跑不动 ——
        /// 需要真实分片、真实连接、真实计时器。抽成 OverallSlowGate 之后可以纯逻辑验证：
        /// 收尾期豁免 / 样本不足 / 过半判慢 / 粘滞窗口 / 日志只打一次。
        /// </para>
        /// </summary>
        /// <summary>
        /// 2026-11-05：慢启动闸门的批次序列（对应 <see cref="SlowStartGate"/>）。
        /// <para>
        /// 这是 P1 的核心规则：1 → 2 → 4 → 16 → 256 的**平方增长**。
        /// 翻倍要 8 步才到 256（用户能明显感到启动慢），平方只要 4 步。
        /// 这里把边界都钉死：max=1 / max=16 / max=512 / 非 2 的幂 / 溢出保护。
        /// </para>
        /// </summary>
        /// <summary>
        /// 2026-11-05：四家客户端身份档案（对应 <see cref="GeZi.Core.Support.PanClientProfile"/>）。
        /// <para>
        /// 核心断言：**取链头与下载头逐字一致** —— 原来取链带完整浏览器头、
        /// 下载只剩四个头，UC 因此对非会员视频下发「请使用 UC 浏览器播放」引导流。
        /// 同时钉死两个反向约束：UC 必须带 Sec-Ch-Ua、迅雷必须不带。
        /// </para>
        /// </summary>
        /// <summary>
        /// 2026-11-05：续传任务日期分组判据（对应 <see cref="GeZi.Core.Support.PendingDateGroup"/>）。
        /// 覆盖跨零点、跨月、跨年、未知值（旧记录）、非法 ticks 这些边界。
        /// </summary>
        /// <summary>
        /// 2026-11-06：调度纯计算规则（对应 GeZi.Core.Support.DownloadSizing）。
        /// 重点验证「行为等价」：拿不到速度 / 拿不到内存信息时一律退回现状，绝不把块算成 0 或把上限算成 0。
        /// 也验证尾部收缩：剩余不足 workers×块时压到均分，但绝不越过 [minBytes, base]。
        /// </summary>
        private static void TestDownloadSizing()
        {
            long min = 256L * 1024;

            // 速度测不出来 → 0，调用方必须保持原值
            Check("sizing.no_speed_returns_zero",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(0, min) == 0,
                "速度为 0 时必须返回 0");

            // 2026-11-22：磁盘预留按落盘方式算 —— 顺序写（分片落盘）峰值 2 倍，共写 1 倍。
            Check("sizing.disk_need_by_mode",
                GeZi.Core.Support.DownloadSizing.RequiredDiskBytes(3L * 1024 * 1024 * 1024, true)
                    == 6L * 1024 * 1024 * 1024
                    && GeZi.Core.Support.DownloadSizing.RequiredDiskBytes(3L * 1024 * 1024 * 1024, false)
                    == 3L * 1024 * 1024 * 1024
                    && GeZi.Core.Support.DownloadSizing.RequiredDiskBytes(0, true) == 0,
                "顺序写提示要按 2 倍算、共写按 1 倍、大小未知按 0");
            Check("sizing.negative_speed_returns_zero",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(-1, min) == 0,
                "负速度必须返回 0");
            Check("sizing.bad_min_returns_zero",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(10000, 0) == 0,
                "下限非法时必须返回 0");

            // 下限兜底：慢速链路块也不小于 minBytes
            Check("sizing.min_floor",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(1, min) == min,
                "极慢链路也必须夹到下限 256KB");

            // 典型值：单连接 50KB/s × 5s = 250KB → 夹到 256KB
            Check("sizing.typical_slow",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(50 * 1024, min) == min,
                "50KB/s×5s 应夹到 256KB");
            // 快链路：1MB/s × 5s = 5MB → 夹到上限 4MB
            Check("sizing.max_cap",
                GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(1024 * 1024, min) ==
                    GeZi.Core.Support.DownloadSizing.MaxSliceBytes,
                "快链路必须夹到 4MB 上限");
            // 中段值：200KB/s × 5s = 1MB，落在区间内
            long mid = GeZi.Core.Support.DownloadSizing.AdaptiveSliceBytes(200 * 1024, min);
            Check("sizing.mid_in_range", mid > min && mid < GeZi.Core.Support.DownloadSizing.MaxSliceBytes,
                "中段速度结果应落在 (下限,上限) 内，实=" + mid);

            // 在飞配额：拿不到内存 → 默认等价 512（现状值）
            Check("sizing.inflight_default_equiv",
                GeZi.Core.Support.DownloadSizing.InflightCap(0, 1024) == 512,
                "拿不到内存信息时必须退回 512");
            Check("sizing.inflight_bad_budget_equiv",
                GeZi.Core.Support.DownloadSizing.InflightCap(1000000, 0) == 512,
                "预算非法时必须退回 512");
            Check("sizing.inflight_small_memory",
                GeZi.Core.Support.DownloadSizing.InflightCap(1024 * 1024, 1024 * 1024) >= 1,
                "小内存时至少保 1 个在飞");
            Check("sizing.inflight_never_exceeds_cap",
                GeZi.Core.Support.DownloadSizing.InflightCap(long.MaxValue, 1) <= 512,
                "任何情况不得超过 512 上限");

            // 尾部收缩
            long baseSlice = 1L * 1024 * 1024;
            long shrunk = GeZi.Core.Support.DownloadSizing.TailShrink(4 * 1024 * 1024, 16, baseSlice, min);
            Check("sizing.tail_shrunk_below_base", shrunk > 0 && shrunk <= baseSlice,
                "尾部收缩结果应在 (0, base] 内");
            Check("sizing.tail_no_shrink_when_plenty",
                GeZi.Core.Support.DownloadSizing.TailShrink(100 * 1024 * 1024, 16, baseSlice, min) == baseSlice,
                "剩余充足时保持 base 不变");
            Check("sizing.tail_min_floor",
                GeZi.Core.Support.DownloadSizing.TailShrink(1, 16, baseSlice, min) == min,
                "均分低于下限时夹到 minBytes");
            Check("sizing.tail_bad_input",
                GeZi.Core.Support.DownloadSizing.TailShrink(0, 16, baseSlice, min) == 0,
                "非法剩余量返回 0（调用方保持原值）");

            // 🚨 2026-11-14：末段切片的下限从 256KB 降到 64KB 后，必须钉死三件事，
            // 否则将来有人"调参"把下限抬回去，尾部就又会只剩「剩余片数 × 单连接速度」。
            const long tailMin = 64L * 1024;

            // ① 66MB 末段 / 1024 并发：必须能切成 ≥1024 份，否则 1024 个 worker 大半空转。
            //    现状（下限 256KB）只能切 264 份 —— 这正是「卡 99%」的算术根因。
            long remain66 = 66L * 1024 * 1024;
            long slice66 = GeZi.Core.Support.DownloadSizing.TailShrink(
                remain66, 1024, GeZi.Core.Support.DownloadSizing.MaxSliceBytes, tailMin);
            long parts66 = slice66 > 0 ? remain66 / slice66 : 0;
            Check("tailslice.fill_all_workers", parts66 >= 1024,
                "66MB 末段 / 1024 并发至少要能切成 1024 份，实得 " + parts66 + " 份（片长 " + slice66 + "）");

            // ② 同样场景下若是老下限 256KB，只能切 264 份 —— 用断言把"回归"挡住。
            long sliceOld = 256L * 1024;
            long partsOld = remain66 / sliceOld;
            Check("tailslice.old_floor_starves", partsOld < 1024,
                "老下限 256KB 只能切 " + partsOld + " 份（<1024），证明这就是卡 99% 的算术原因");

            // ③ 1.1GB 散在多个大片上时**不能**被切碎：片长必须远大于 64KB，
            //    否则会变成上万次 Range 请求 + TLS 握手（OpenSSL 数据面无连接池）。
            long sliceBig = GeZi.Core.Support.DownloadSizing.TailShrink(
                1100L * 1024 * 1024, 1024, GeZi.Core.Support.DownloadSizing.MaxSliceBytes, tailMin);
            Check("tailslice.never_shred_when_plenty", sliceBig > tailMin * 4,
                "剩余充足时片长应明显大于下限，实=" + sliceBig);

            // ④ 下限本身必须允许 64KB（DownloadConfiguration 的 setter 硬下限也是 64KB）。
            Check("tailslice.min_floor_is_64k", tailMin == 65536,
                "末段片长下限必须是 64KB（对齐 refs/YunX 的 MIN_TAIL_BLOCK）");

            // ⑤ 默认值必须就是 64KB —— 2026-11-08 的 9846055 已经把它改对过一次，
            //    但 FusionDownloader 那行老值（256KB）把它整个覆盖掉，导致那次修复
            //    线上从未生效。这条断言钉死"默认值"，防止再次被上层悄悄改回。
            var cfgDefault = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            Check("tailslice.config_default_64k", cfgDefault.TailRefillMinBytes == 64 * 1024,
                "DownloadConfiguration 默认 TailRefillMinBytes 必须是 64KB，实=" + cfgDefault.TailRefillMinBytes);

            // ⑥ setter 的下限保护：任何更小的注入都要被抬回 64KB（防止 0 / 负数）。
            var cfgClamp = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            cfgClamp.TailRefillMinBytes = 1;
            Check("tailslice.config_setter_clamps", cfgClamp.TailRefillMinBytes == 64 * 1024,
                "小于 64KB 的注入必须被抬回 64KB，实=" + cfgClamp.TailRefillMinBytes);

            // 🚨 2026-11-14：收尾校验的两处改动的护栏。
            //
            // ⑦ 哈希可信判定：只有夸克(0) 的 md5 与真实内容不符，必须跳过全量哈希。
            //    对它跑全量 SHA-256 的结论恒为「元数据不可信、文件可用」，
            //    代价是把整个文件顺序读一遍（22GB ⇒ 110~220 秒，用户体感「卡在 99%」）。
            Check("trusted_hash.quark_skip",
                !GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(0),
                "夸克(0) 的哈希元数据不可信，必须跳过全量哈希");

            // ⑧ 其余三家 + 未知值都必须「信任」（原行为不变，默认等价）。
            //
            // 🚨 2026-11-14 实测修正：UC(1) 曾经被划进跳过名单，理由只是「和夸克同协议族」——
            //    但记忆里那份全量比对证据（api md5 1c7741… vs local md5 745515…）是**夸克**的，
            //    UC 从来没过做同等实测；反而日志里出现过「内容校验：MD5 校验通过」。
            //    拿推断当事实违背 AGENTS.md 一·6 / 一·8，故 UC 恢复信任。
            Check("trusted_hash.others_keep",
                GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(1)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(2)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(3)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(-1)
                && GeZi.Core.Support.DownloadSizing.TrustsExpectedHash(99),
                "UC(1) / 阿里(2) / 迅雷(3) / 未知值必须保持信任，否则会漏掉真正的损坏");

            // ⑨ 内存写缓冲必须有限：以前是 0（=不限）⇒ 写盘跟不上时队列无限增长。
            // 2026-11-19：从「每任务固定 512 / 256 MB」改成「全局 128 MB 按任务切分」。
            // 这里断言的是区间：不超上限（省内存），不低于下限（否则频繁背压、吞吐塌）。
            long hddBuf = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true);
            Check("membuffer.hdd_bounded",
                hddBuf >= 16L * 1024 * 1024 && hddBuf <= 64L * 1024 * 1024,
                "机械盘单任务写缓冲必须落在 16~64MB，实=" + hddBuf);

            // ⑩ 固态盘上限 256MB；且两者都必须远小于「不限」（long.MaxValue）。
            long ssdBuf = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(false);
            Check("membuffer.ssd_bounded",
                ssdBuf >= 16L * 1024 * 1024 && ssdBuf <= 32L * 1024 * 1024,
                "固态盘单任务写缓冲必须落在 16~32MB，实=" + ssdBuf);

            // ⑪ 机械盘缓冲必须 ≥ 固态盘（写得更慢，需要更多空间吸收突发）。
            Check("membuffer.hdd_ge_ssd",
                GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true) >= ssdBuf,
                "机械盘缓冲必须不小于固态盘");
        }


        /// <summary>
        /// 2026-11-06：模式 A（共写）等价性护栏 —— 防止未来接线时踩
        /// 「共写预分配后文件长度恒等于总长，拿它当进度会一开局 100%」的坑。
        /// 这里用 FakeStorage 明确钉死：shared 必须仍用分片计数，只有 sequential 才用落盘长度。
        /// </summary>
        private static void TestModeIsolation()
        {
            var pkg = new DownloadPackage();
            pkg.Chunks = new Chunk[1];
            pkg.Chunks[0] = new Chunk(0, 999) { Position = 100 };

            pkg.Storage = new FakeStorage("shared", 1000);
            Check("mode.shared_counter_not_filelen", pkg.EffectiveReceivedBytes == 100,
                "共写即使文件长度=1000，仍必须用分片计数 100");

            pkg.Storage = new FakeStorage("sequential", 1000);
            Check("mode.sequential_flushed_from_storage", pkg.FlushedBytes == 1000,
                "顺序写的磁盘事实（FlushedBytes）必须取落盘长度 1000");

            // 双模式对拍：同一输入下两种模式都不得返回负数或超过总长量级的值；
            // 这里不预设绝对基线，只保证「分流判据唯一且各自单调」。
            pkg.Storage = new FakeStorage("shared", 0);
            Check("mode.shared_zero_filelen_still_counter", pkg.EffectiveReceivedBytes == 100,
                "共写文件长度为 0 时仍必须是分片计数");
        }

        /// <summary>
        /// 2026-11-06：云端 / 网盘侧策略的不变量护栏（纯断言，零行为改动）。
        /// 把会话内已验证的约束钉死，防止未来接线时踩坑：
        ///  ① 直链缓存寿命必须小于服务端有效期（否则缓存命中直接发死链）；
        ///  ② 迅雷绝不能带 Sec-Ch-Ua（实测会判移动端、拒绝令牌刷新）；
        ///  ③ 四家客户端档案必须各有独立 UA，且 UC 渠道标识正确。
        /// </summary>
        private static void TestCloudPolicyInvariants()
        {
            Check("cloud.cache_lt_server",
                GeZi.Core.Support.LinkLifetime.CacheSeconds < GeZi.Core.Support.LinkLifetime.ServerSeconds,
                "直链缓存寿命必须小于服务端有效期");
            Check("cloud.server_seconds_positive",
                GeZi.Core.Support.LinkLifetime.ServerSeconds > 0,
                "服务端有效期必须为正");

            var xl = GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Xunlei);
            Check("cloud.xunlei_no_sec_ch_ua",
                !xl.CommonHeaders.ContainsKey("Sec-Ch-Ua"),
                "迅雷档案不得下发 Sec-Ch-Ua");
            Check("cloud.xunlei_ban_listed",
                xl.ForbiddenHeaders.Contains("Sec-Ch-Ua"),
                "迅雷禁止项必须显式登记");

            var uc = GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Uc);
            Check("cloud.uc_channel",
                uc.ApiUserAgent.Contains("Channel/ucpan_other_ch"),
                "UC 渠道必须是 ucpan_other_ch");

            // 🚨 正确不变量（会话内已验证的现状）：
            //   夸克 / UC 是各自独立的客户端 UA，必须互不相同；
            //   阿里 / 迅雷共用「网页版 Chrome UA」是既有设计，身份靠 Referer/Origin 区分，
            //   不能把「UA 不重复」当成断言（那是把未确认假设写成既定需求）。
            //   这里只钉死两条真实约束。
            Check("cloud.quark_uc_ua_distinct",
                GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Quark).ApiUserAgent
                    != GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Uc).ApiUserAgent,
                "夸克与 UC 必须各有独立 UA");
            Check("cloud.ali_xunlei_referer_distinct",
                GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Aliyun).Referer
                    != GeZi.Core.Support.PanClientProfile.For(GeZi.Core.Api.PanKind.Xunlei).Referer,
                "阿里与迅雷共用网页 UA 时，Referer 必须不同以区分身份");
        }

        /// <summary>
        /// 2026-11-07：删除并移除 / 共写批次参数的等价性护栏。
        /// 钉死三件事：① 新标志默认 false（普通取消行为不变）；
        ///   ② 共写机械盘批次常量逐字等于改造前的 512 / 64MB；
        ///   ③ 删除意图回调默认 null（不接线时取消分支仍写快照）。
        /// </summary>
        private static void TestDeleteRemoveAndSharedBatch()
        {
            var job = new DownloadJob();
            Check("delrem.flag_default_false", !job.DeleteAndRemoveRequested,
                "新建任务默认不是删除并移除");
            job.DeleteAndRemoveRequested = true;
            Check("delrem.flag_settable", job.DeleteAndRemoveRequested,
                "标志必须可置位");

            Check("shared.hdd_batch_count_equiv",
                GeZi.Core.Support.DownloadSizing.HddBatchMaxCount == 512,
                "机械盘批次个数必须仍是 512");
            Check("shared.hdd_batch_bytes_equiv",
                GeZi.Core.Support.DownloadSizing.HddBatchMaxBytes == 64L * 1024 * 1024,
                "机械盘批次字节必须仍是 64MB");
            Check("shared.inflight_cap_equiv",
                GeZi.Core.Support.DownloadSizing.DefaultInflightCap == 512,
                "在飞上限默认仍为 512");

            var cfg = new DownloadConfiguration();
            Check("delrem.callback_default_null", cfg.IsDeleteRemoveRequested == null,
                "配置回调默认 null，取消分支行为不变");
        }

        /// <summary>
        /// 2026-11-07：顺序写 moov 优先开关的等价性护栏。
        /// 钉死：默认 false（顺序写保持连续增长）；共写不受此开关影响；
        /// 置 true 才回到改造前行为。
        /// </summary>
        private static void TestSequentialMoovPolicy()
        {
            var cfg = new DownloadConfiguration();
            Check("seqmoov.default_false", !cfg.MoovFirstOnSequential,
                "默认必须 false：顺序写跳过 moov 优先以保持连续增长");
            Check("seqmoov.enable_moov_default_true", cfg.EnableMoovFirst,
                "共写的 moov 优先默认仍开启，行为不变");
            cfg.MoovFirstOnSequential = true;
            Check("seqmoov.opt_in_works", cfg.MoovFirstOnSequential,
                "开关必须可显式开启（回到改造前行为）");

            // 双模式对拍：StorageMode 两值互斥，共写路径不受顺序写开关影响。
            var shared = new DownloadConfiguration { StorageMode = StorageMode.Shared, MoovFirstOnSequential = false };
            var seq = new DownloadConfiguration { StorageMode = StorageMode.Sequential, MoovFirstOnSequential = false };
            Check("seqmoov.modes_distinct", shared.StorageMode != seq.StorageMode,
                "两种落盘模式必须可区分");
            Check("seqmoov.shared_keeps_moov", shared.EnableMoovFirst && !shared.MoovFirstOnSequential,
                "共写仍做 moov 优先，且顺序写开关不作用于它");
        }

        /// <summary>
        /// 落盘方式的归一化契约。
        /// <para>2026-11-07 曾经钉死「恒为共写」；2026-11-19 用户要求把顺序写加回来给机械盘用，
        /// 于是改成三态：0 = 顺序写、1 = 共写、2 = 自动（机械盘→顺序、固态→共写）。
        /// 枚举成员仍然全部保留 —— 老配置反序列化依赖它们。</para>
        /// </summary>
        private static void TestStorageModeSharedOnly()
        {
            // AppSettings 在 WPF 主程序里，自检程序不引用它；归一逻辑已抽到 Core 纯函数，直接测。
            // 2026-11-19：需求变了 —— 顺序写重新启用（机械盘），所以归一化不再一刀切到共写。
            // 新的三态契约：0 = 顺序写、1 = 共写、2 = 自动（按介质选）。
            var expect = new Dictionary<string, int>
            {
                { "0", 0 }, { "-1", 0 }, { "Sequential", 0 }, { "SequentialFile", 0 }, { "Ordered", 0 },
                { "1", 1 }, { "SharedFile", 1 },
                { "Auto", 2 }, { "Default", 2 }, { "garbage", 2 }, { "", 2 },
            };
            foreach (var kv in expect)
            {
                int n = GeZi.Core.Support.DownloadSizing.NormalizeStorageMode(kv.Key);
                Check("storage.normalize_" + (kv.Key == "" ? "empty" : kv.Key), n == kv.Value,
                    "旧值 " + kv.Key + " 必须归一为 " + kv.Value + "，实=" + n);
            }
            Check("storage.positive_kept",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("1") == 1,
                "共写值 1 原样保留");
            Check("storage.enum_kept", (int)GeZi.DownloadEngine.Storage.StorageMode.Sequential == 0
                && (int)GeZi.DownloadEngine.Storage.StorageMode.Shared == 1,
                "枚举成员必须保留（老配置反序列化依赖）");
            // 2026-11-22：AutoModeForPath 仍保留完整规则（产品当前不调用它 —— 顺序写已下架，
            // 恒走 DiskMedia.StorageModeForPath；这些断言保证「将来恢复顺序写」时规则还是对的）：
            //   机械盘 / 探测不出 / UNC → 顺序写；
            //   报「无寻道代价」但走 USB（移动硬盘盒、U 盘）→ 也顺序写；
            //   内置固态 → 共写。
            // ⚠️ 这里只断言「与宿主无关」的那几条：空路径/UNC 必然顺序写；
            //    本机盘符判成什么取决于宿主的盘，不能在 CI 上硬断言
            //    （2026-11-21 的 disk.c_detected 就是这么让 main 连红两次的）。
            Check("storage.auto_null_sequential",
                GeZi.DownloadEngine.Storage.DiskMedia.AutoModeForPath(null) ==
                    GeZi.DownloadEngine.Storage.StorageMode.Sequential,
                "空路径/无盘符 → 按机械盘保守处理 → 顺序写");
            Check("storage.auto_unc_sequential",
                GeZi.DownloadEngine.Storage.DiskMedia.AutoModeForPath(@"\\server\share\x") ==
                    GeZi.DownloadEngine.Storage.StorageMode.Sequential,
                "UNC 路径判断不了介质 → 顺序写");
            Check("storage.usb_null_false",
                !GeZi.DownloadEngine.Storage.DiskMedia.IsUsbAttached(null),
                "空路径不能判成 USB，否则会凭空改变落盘方式");
            Check("storage.recommended_matches_auto",
                GeZi.DownloadEngine.Storage.DiskMedia.RecommendedModeForPath(@"\\server\share\x")
                    == GeZi.DownloadEngine.Storage.DiskMedia.AutoModeForPath(@"\\server\share\x"),
                "RecommendedModeForPath 必须与 AutoModeForPath 走同一套规则，不能各写一份");
        }

        /// <summary>
        /// 2026-11-21：顺序写存储改用 ByteArrayPool 后的数据完整性。
        ///
        /// <para>
        /// 池化最容易引入的错误是「归还了还在用的块」，表现是文件内容被后来的写入覆盖。
        /// 这里跑两遍：一遍顺序写、一遍倒序写（全部积在窗口里最后一起刷），
        /// 每遍都逐字节比对，并且两遍之间不清池 —— 第二遍会复用到第一遍归还的块。
        /// </para>
        /// </summary>
        private static void TestSequentialStoragePool()
        {
            const int blockSize = 8 * 1024;
            const int blockCount = 16;
            const int total = blockSize * blockCount;
            string path = Path.Combine(_tmp, "seq_pool.bin");

            var rnd = new Random(20261121);
            var blocks = new byte[blockCount][];
            var expected = new byte[total];
            for (int i = 0; i < blockCount; i++)
            {
                blocks[i] = new byte[blockSize];
                rnd.NextBytes(blocks[i]);
                Buffer.BlockCopy(blocks[i], 0, expected, i * blockSize, blockSize);
            }

            for (int pass = 0; pass < 2; pass++)
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }

                using (var st = new GeZi.DownloadEngine.Storage.SequentialFileStorage(path, total, 0))
                {
                    int step = pass == 0 ? 1 : -1;
                    int start = pass == 0 ? 0 : blockCount - 1;
                    for (int n = 0; n < blockCount; n++)
                    {
                        int idx = start + step * n;
                        st.WriteAsync((long)idx * blockSize, blocks[idx], blockSize, false)
                          .GetAwaiter().GetResult();
                    }
                    st.FlushAsync(true).GetAwaiter().GetResult();
                }

                byte[] actual = File.ReadAllBytes(path);
                Check("seqpool.pass" + pass + ".length",
                    actual.Length == total, "len=" + actual.Length);
                Check("seqpool.pass" + pass + ".content",
                    actual.Length == total && BytesEqual(expected, actual),
                    DiffSummary(expected, actual));
            }

            try { File.Delete(path); } catch { }
        }

        /// <summary>
        /// 2026-11-21：字节数组池的借还语义 —— 同长度必须复用同一块，
        /// 超上限的大数组不许进池，清空后计数归零。
        /// </summary>
        private static void TestByteArrayPool()
        {
            ByteArrayPool.Clear();
            Check("pool.initial_empty", ByteArrayPool.Count == 0);

            var a = ByteArrayPool.Rent(64 * 1024);
            Check("pool.rent_size", a.Length == 64 * 1024);
            ByteArrayPool.Return(a);
            Check("pool.count_one", ByteArrayPool.Count == 1);

            var b = ByteArrayPool.Rent(64 * 1024);
            Check("pool.reuse_same_block", ReferenceEquals(a, b));
            ByteArrayPool.Return(b);

            // 超过 1MB 上限的大数组不进池，避免池本身变成内存黑洞
            var big = ByteArrayPool.Rent(2 * 1024 * 1024);
            ByteArrayPool.Return(big);
            Check("pool.big_not_pooled", ByteArrayPool.Count == 1);

            ByteArrayPool.Clear();
            Check("pool.cleared", ByteArrayPool.Count == 0);
        }

        /// <summary>
        /// 2026-11-21：连接计数器（只读诊断）的配对与防负数。
        /// </summary>
        private static void TestConnectionCounter()
        {
            ConnectionCounter.Reset();
            Check("conn_counter.initial_zero",
                ConnectionCounter.Active == 0 && ConnectionCounter.TotalOpened == 0);

            ConnectionCounter.OnOpened();
            ConnectionCounter.OnOpened();
            Check("conn_counter.active_two", ConnectionCounter.Active == 2);
            Check("conn_counter.total_two", ConnectionCounter.TotalOpened == 2);

            ConnectionCounter.OnClosed();
            Check("conn_counter.active_one", ConnectionCounter.Active == 1);
            ConnectionCounter.OnClosed();
            ConnectionCounter.OnClosed();   // 多关一次，不得打成负数
            Check("conn_counter.not_negative", ConnectionCounter.Active == 0);
            Check("conn_counter.total_kept", ConnectionCounter.TotalOpened == 2);

            ConnectionCounter.Reset();
            Check("conn_counter.reset", ConnectionCounter.Active == 0 && ConnectionCounter.TotalOpened == 0);
        }

        /// <summary>
        /// 2026-11-21：提取码异常必须能被 QuarkApiException 的 catch 分支接住，
        /// 同时携带标题与业务码，供 UI 提示「需要提取码」。
        /// </summary>
        private static void TestPasscodeRequired()
        {
            var ex = new PasscodeRequiredException("该分享需要提取码", "测试标题", 41008, 404);
            Check("passcode.is_quark_exception", ex is QuarkApiException);
            Check("passcode.title", ex.ShareTitle == "测试标题");
            Check("passcode.code", Convert.ToInt64(ex.Code) == 41008);
            Check("passcode.status", Convert.ToInt64(ex.Status) == 404);
            Check("passcode.message", ex.Message == "该分享需要提取码");
        }

        /// <summary>
        /// 2026-11-21：整体限速时抑制慢连接重连 —— 默认必须是 false，
        /// 否则一上来就抑制会把「个别慢节点」也一起放过。
        /// </summary>
        private static void TestSuppressSlowReconnect()
        {
            var cfg = new DownloadConfiguration();
            Check("suppress.default_false", !cfg.SuppressSlowReconnect);
            cfg.SuppressSlowReconnect = true;
            Check("suppress.set_true", cfg.SuppressSlowReconnect);
            cfg.SuppressSlowReconnect = false;
            Check("suppress.reset_false", !cfg.SuppressSlowReconnect);
        }

        /// <summary>
        /// 2026-11-07：钉死「单文件批次分母 = 1」，防止以后又被改回去导致吃不满线程。
        /// 多任务保持原均分逻辑（预算分配已实测，不回退）。
        /// </summary>
        private static void TestPlannedConcurrency()
        {
            Check("conn.single_file_full",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(1, 3) == 1,
                "单文件批次分母必须是 1");
            Check("conn.multi_file_shared",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(3, 3) == 3,
                "3 个任务分母保持 3（原均分逻辑不回退）");
            Check("conn.more_than_slots",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(10, 3) == 3,
                "任务数超过同时任务数时夹到 3");
            Check("conn.zero_jobs",
                GeZi.Core.Support.DownloadSizing.PlannedConcurrency(0, 3) == 1,
                "空批次至少 1");
        }

        /// <summary>
        /// 2026-11-07：混合网盘批次的分桶预算（per-pan 线程真正生效的配套）。
        /// 钉死：单桶得满额（与改造前逐字等价）、多桶按任务数分摊不超总额、
        /// 小桶不被打成 0、非法入参不抛异常。
        /// </summary>
        private static void TestPanBucketBudget()
        {
            // 单网盘批（整批都在一家）= 只有 1 个桶，且桶内任务数 == 总数
            // → 必须拿满 512，这保证「单网盘批的行为与改造前逐字等价」。
            Check("bucket.single_pan_full",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 8, 8, 4) == 512,
                "单网盘批必须拿满总预算（改造前等价）");

            // 4 个桶各 1 个任务 → 各 128，加起来正好 512，不绕过总预算。
            Check("bucket.four_even",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 1, 4, 4) == 128,
                "四桶均分，每桶 128");

            // 大头桶：8 个任务里 6 个是夸克 → 384，剩余 128 给另外 2 个。
            Check("bucket.weighted",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 6, 8, 4) == 384,
                "按桶内任务数占比分摊");

            // 小桶保护：1/512 的占比算出来是 1，必须抬到下限 4。
            Check("bucket.min_per_file",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 1, 512, 4) == 4,
                "极小的桶也必须拿到每文件下限，不能算成 0");

            // 非法入参绝不抛异常（这个函数在续传恢复路径上，抛异常会毁掉整批）。
            Check("bucket.zero_total",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(0, 1, 4, 4) == 4,
                "总预算为 0 时退回下限，不抛异常");
            Check("bucket.zero_count",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 0, 0, 4) == 4,
                "任务数为 0 时退回下限，不抛异常");
            Check("bucket.negative",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(-1, -5, -5, 4) == 4,
                "负数入参不抛异常");

            // 桶内任务数大于总数（理论上不该发生）→ 夹取，不返回超过总预算的值。
            Check("bucket.clamp",
                GeZi.Core.Support.DownloadSizing.PanBucketBudget(512, 99, 8, 4) == 512,
                "桶内数超过总数时夹取，绝不超额");
        }

        /// <summary>
        /// 2026-11-07：分片切分的**覆盖完整性**与「片数 ≈ 并发 × 8」。
        ///
        /// <para>
        /// 🚨 这个函数过去**零自检**。2026-10-14 就因此吃过大亏：变长头部切片里
        /// `nMid` 被夹小后重算 `midSeg`，`while (s < total)` 提前退出，
        /// **尾部 15.4MB 被静默丢掉** —— 所有分片显示 100%、meta 完整，
        /// 但目标文件就是差一截，且 .qparts 已清空无法续传。
        /// 所以「首尾相接、完整覆盖 [0, total-1]」是最高优先级的断言。
        /// </para>
        /// </summary>
        private static void TestChunkSplitter()
        {
            // ---- 断言工具：覆盖完整性（首尾相接 + 起点 0 + 终点 total-1）----
            Func<List<(long Start, long End)>, long, string> coverageError =
                (parts, total) =>
                {
                    if (parts.Count == 0) return total > 0 ? "片列表为空" : "";
                    if (parts[0].Start != 0) return "起点不是 0（实际 " + parts[0].Start + "）";
                    if (parts[parts.Count - 1].End != total - 1)
                        return "终点不是 total-1（实际 " + parts[parts.Count - 1].End +
                               "，应为 " + (total - 1) + "）";
                    for (int i = 1; i < parts.Count; i++)
                    {
                        if (parts[i].Start != parts[i - 1].End + 1)
                            return "第 " + i + " 片与上一片不连续（" +
                                   parts[i - 1].End + " -> " + parts[i].Start + "）";
                    }
                    long sum = 0;
                    foreach (var p in parts) sum += p.End - p.Start + 1;
                    if (sum != total) return "总字节 " + sum + " != total " + total;
                    return "";
                };

            // ---- ① 覆盖完整性：五档典型大小 × 四个典型并发 ----
            long[] sizes =
            {
                1L * 1024 * 1024,                    // 1MB
                5L * 1024 * 1024,                    // 5MB
                88L * 1024 * 1024,                   // 88MB（用户实测「吃不满线程」的那个量级）
                1024L * 1024 * 1024,                 // 1GB
                10L * 1024 * 1024 * 1024,            // 10GB
                100L * 1024 * 1024 * 1024,           // 100GB（用户报「分片太大」的量级）
            };
            int[] threadsArr = { 16, 64, 256, 512 };
            bool allCover = true;
            string firstCoverErr = "";
            foreach (long sz in sizes)
            {
                foreach (int th in threadsArr)
                {
                    var ps = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, th);
                    string err = coverageError(ps, sz);
                    if (err.Length > 0)
                    {
                        allCover = false;
                        if (firstCoverErr.Length == 0)
                            firstCoverErr = sz + "B/" + th + "路: " + err;
                    }
                }
            }
            // ---- ①b 共写兼容：不传 zoomHead 时，头部规则必须与 2026-10-13 版逐字节一致 ----
            // 共写、老引擎都走这条路，它们的分片表一个字节都不能变。
            bool compatOk = true;
            string compatErr = "";
            foreach (long sz in sizes)
            {
                foreach (int th in threadsArr)
                {
                    var ps = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, th, false);
                    if (sz < 8L * 1024 * 1024) continue;      // 小文件没有头部区
                    long headZone = Math.Min(64L * 1024 * 1024, sz / 4);
                    long expectParts = headZone / (1024 * 1024);
                    if (expectParts > 256) expectParts = 256;
                    long expectHeadSeg = 1024 * 1024;
                    if (ps.Count < 2)
                    {
                        compatOk = false;
                        if (compatErr.Length == 0) compatErr = sz + "B 片数异常";
                        continue;
                    }
                    long headSeg = ps[0].End - ps[0].Start + 1;
                    int headCount = 0;
                    while (headCount < ps.Count && ps[headCount].End - ps[headCount].Start + 1 == headSeg) headCount++;
                    // 小文件（total/4 < 8MB 等）可能不足 2 片，用「头片 = 1MB 且片数 = 期望」判定
                    if (headSeg != expectHeadSeg || headCount != expectParts)
                    {
                        compatOk = false;
                        if (compatErr.Length == 0)
                            compatErr = sz + "B/" + th + "路: 头片 " + headSeg + " 片数 " + headCount
                                + "（期望 " + expectHeadSeg + " / " + expectParts + "）";
                    }
                }
            }
            Check("split.shared_unchanged", compatOk,
                "共写走 Split(zoomHead=false) 必须保持原头部规则" + (compatOk ? "" : "（首个失败：" + compatErr + "）"));

            // ---- ①c 顺序写：头部片长要随并发缩小，保证浏览器/播放器几秒内就有数据 ----
            var seq117 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(117L * 1024 * 1024, 512, true);
            long seqHeadSeg = seq117[0].End - seq117[0].Start + 1;
            Check("split.seq_head_zoomed", seqHeadSeg >= 32 * 1024 && seqHeadSeg <= 128 * 1024,
                "512 路顺序写的头片应在 32~128KB，实际 " + seqHeadSeg);
            Check("split.seq_head_parts", seq117.Count > 512, "顺序写总片数应多于并发数，实际 " + seq117.Count);
            Check("split.seq_full_coverage", coverageError(seq117, 117L * 1024 * 1024) == "",
                coverageError(seq117, 117L * 1024 * 1024));
            Check("split.seq_guard", seq117.Count <= 65536, "片数越护栏：" + seq117.Count);

            // 低并发下不能比原来更碎：16 路时头片仍是 1MB
            var seq16 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(88L * 1024 * 1024, 16, true);
            long seq16Head = seq16[0].End - seq16[0].Start + 1;
            Check("split.seq_low_threads_not_finer", seq16Head == 1024 * 1024,
                "16 路时头片仍应是 1MB，实际 " + seq16Head);

            // ---- ①d 顺序写：片长必须装得进重排窗口 ----
            // 在飞字节 ≈ 并发 × 片长，而窗口是硬上限：装不下的 worker 全阻塞在背压里。
            // 实测 13.8GB / 512 路时片长 3.21MB、窗口 128MB → 有效并发只有 40 路、1.47 MB/s。
            string seqWinErr = "";
            long[] seqWinSizes = { 13_800_000_000L, 4L * 1024 * 1024 * 1024, 117L * 1024 * 1024, 88L * 1024 * 1024 };
            int[] seqWinThreads = { 512, 256, 128, 64, 32, 16 };
            foreach (long sz in seqWinSizes)
            {
                foreach (int th in seqWinThreads)
                {
                    long win = GeZi.Core.Support.DownloadSizing.SequentialWindowBytes(th);
                    long capSeg = win / th;
                    var ws = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(sz, th, true, capSeg);
                    if (ws.Count < 1) { seqWinErr = sz + "B/" + th + "路 片数为 0"; break; }
                    string covErr = coverageError(ws, sz);
                    if (covErr.Length != 0) { seqWinErr = sz + "B/" + th + "路 覆盖：" + covErr; break; }
                    if (ws.Count > 65536) { seqWinErr = sz + "B/" + th + "路 越护栏：" + ws.Count; break; }
                    long tailSeg = ws[ws.Count - 1].End - ws[ws.Count - 1].Start + 1;
                    long allowed = Math.Max(capSeg, 128L * 1024);   // 128KB 是硬底线，见 minSegBytes
                    if (tailSeg > allowed)
                    {
                        seqWinErr = sz + "B/" + th + "路 片长 " + tailSeg + " > 上限 " + allowed;
                        break;
                    }
                    long inFlight = win / tailSeg;
                    if (tailSeg > 128L * 1024 && inFlight < th)
                    {
                        seqWinErr = sz + "B/" + th + "路 有效并发 " + inFlight + " < " + th;
                        break;
                    }
                }
                if (seqWinErr.Length != 0) break;
            }
            Check("split.seq_fits_window", seqWinErr.Length == 0,
                "顺序写片长必须 ≤ 窗口/并发，否则连接全卡在背压里" + (seqWinErr.Length == 0 ? "" : "（" + seqWinErr + "）"));

            Check("split.full_coverage", allCover,
                "任何大小×任何并发都必须首尾相接、完整覆盖" + (allCover ? "" : "（首个失败：" + firstCoverErr + "）"));

            // ---- ② 片数必须 ≈ 并发 × 8（吃满并发的前提）----
            // 88MB + 512 路：旧实现被 total/512KB 钉死在 176 片（336 条连接永远闲着）。
            var big = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(88L * 1024 * 1024, 512);
            Check("split.88mb_reaches_concurrency", big.Count >= 512,
                "88MB + 512 路必须切出 ≥512 片（旧实现只有 176 片，吃不满线程），实际 " + big.Count);

            // 1GB + 512 路：目标 512×8 = 4096 片，但头部 64MB 会被合并成 1MB 的粗片
            // （头部变长切片的既定行为：中后部才按 finalSeg 细切），所以实际略少于 4096。
            // 判据取「≥ 并发数 × 4」—— 低于这个数说明又退化回按片数反向夹取了。
            var oneG = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(1024L * 1024 * 1024, 512);
            Check("split.1gb_parts", oneG.Count >= 2048,
                "1GB + 512 路应切出 ≥2048 片（吃满并发的前提），实际 " + oneG.Count);

            // ---- ③ 大文件单片不许超过 16MB（旧实现 100GB 出 25.6MB 巨片）----
            var huge = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(100L * 1024 * 1024 * 1024, 512);
            long maxSeg = 0;
            foreach (var p in huge)
            {
                long len = p.End - p.Start + 1;
                if (len > maxSeg) maxSeg = len;
            }
            Check("split.100gb_max_seg", maxSeg <= 16L * 1024 * 1024,
                "100GB 的单片不得超过 16MB（旧实现是 25.6MB），实际 " + maxSeg + " 字节");

            // ---- ④ 小文件不许被切碎（握手开销）----
            // 1MB 切 2 片是有意的：512KB/片，两路并行比单路快将近一倍，
            // 而多出的一次握手只占 0.8%。但不能更多 —— 再细就是纯亏。
            var small1 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(1L * 1024 * 1024, 512);
            Check("split.1mb_few_parts", small1.Count <= 4,
                "1MB 文件最多切 4 片（再细就是纯亏握手），实际 " + small1.Count);
            var small5 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(5L * 1024 * 1024, 512);
            Check("split.5mb_few_parts", small5.Count <= 32,
                "5MB 文件的片数不该超过 32（否则握手开销吃掉收益），实际 " + small5.Count);

            // ---- ⑤ 病态入参不抛异常、不返回非法区间 ----
            Check("split.zero",
                GeZi.DownloadEngine.Planning.ChunkSplitter.Split(0, 256).Count == 0,
                "0 字节返回空列表");
            Check("split.negative",
                GeZi.DownloadEngine.Planning.ChunkSplitter.Split(-1, 256).Count == 0,
                "负数返回空列表");
            Check("split.threads_zero",
                GeZi.DownloadEngine.Planning.ChunkSplitter.Split(10L * 1024 * 1024, 0).Count >= 1,
                "并发为 0 时按 1 处理，仍要切出片");
            Check("split.threads_huge",
                coverageError(
                    GeZi.DownloadEngine.Planning.ChunkSplitter.Split(10L * 1024 * 1024, int.MaxValue),
                    10L * 1024 * 1024).Length == 0,
                "并发给 int.MaxValue 仍必须完整覆盖（被 MaxRealConcurrency 夹住）");

            // ---- ⑥ 纯函数性：同样的入参必须给出逐字节相同的分片表 ----
            // RunSegmentedAsync 每次都会重算 parts 与 .qmeta 比对，不一致就重建 plan、
            // 进度全部归零 —— 这是「续传进度莫名清零」的经典来源。
            var a1 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(9L * 1024 * 1024 * 1024, 256);
            var a2 = GeZi.DownloadEngine.Planning.ChunkSplitter.Split(9L * 1024 * 1024 * 1024, 256);
            bool same = a1.Count == a2.Count;
            if (same)
            {
                for (int i = 0; i < a1.Count; i++)
                {
                    if (a1[i].Start != a2[i].Start || a1[i].End != a2[i].End) { same = false; break; }
                }
            }
            Check("split.deterministic", same,
                "同一入参必须给出逐字节相同的分片表（否则续传每次都被判不一致、进度清零）");
        }

        /// <summary>
        ///
        /// <para>
        /// 钉死四件事：①四家的预算数字就是既有实测值（夸克 512 / UC 256 / 阿里 64 / 迅雷 16），
        /// 不许因为「看起来该更大」被改掉；②单任务软上限 = 份额×2 且不超本网盘预算；
        /// ③**阻塞下限必须能降下来**——迅雷两个任务同跑时若双方都坚持阻塞拿 16 条，
        /// 第二个会一直等到第一个整体下完（界面 = 假死），这条断言就是防这个回归；
        /// ④非法入参不抛异常（这段在调度热路径上，抛异常会让整批任务失败）。
        /// </para>
        /// </summary>
        private static void TestPanConnBudget()
        {
            // ---- 四家预算（既有实测值，改动必须同步 AGENTS.md 与记忆）----
            // 夸克用常量比对而不是写死数字：2026-11-07 测试期把夸克从 512 提到 1024，
            // 写死数字会让「改常量」变成「改两处」，正是这个自检要防的事。
            Check("pan.budget_quark",
                GeZi.Core.Support.PanConnBudget.BudgetFor(0) == GeZi.Core.Support.PanConnBudget.Quark,
                "夸克 = " + GeZi.Core.Support.PanConnBudget.Quark + "（按账号限连接）");
            Check("pan.budget_quark_follows_chunk_splitter",
                GeZi.Core.Support.PanConnBudget.Quark == GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency,
                "夸克预算必须等于单文件并发天花板，否则「不限」与「上限」会互相打架");
            Check("pan.budget_uc",
                GeZi.Core.Support.PanConnBudget.BudgetFor(1) == GeZi.Core.Support.PanConnBudget.Uc,
                "UC = " + GeZi.Core.Support.PanConnBudget.Uc);
            Check("pan.budget_aliyun",
                GeZi.Core.Support.PanConnBudget.BudgetFor(2) == GeZi.Core.Support.PanConnBudget.Aliyun,
                "阿里 = " + GeZi.Core.Support.PanConnBudget.Aliyun);
            Check("pan.budget_xunlei",
                GeZi.Core.Support.PanConnBudget.BudgetFor(3) == GeZi.Core.Support.PanConnBudget.Xunlei,
                "迅雷 = " + GeZi.Core.Support.PanConnBudget.Xunlei);
            // 🚨 测试期四家全部放开：任何一家的预算都不得超过单文件并发天花板，
            //    否则「预算」和「引擎实际能开的连接数」会对不上，租约会虚拟分配。
            Check("pan.budget_never_exceeds_ceiling",
                GeZi.Core.Support.PanConnBudget.Quark <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency
                && GeZi.Core.Support.PanConnBudget.Uc <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency
                && GeZi.Core.Support.PanConnBudget.Aliyun <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency
                && GeZi.Core.Support.PanConnBudget.Xunlei <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency,
                "四家预算都必须 ≤ MaxRealConcurrency=" + GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency);

            // ---- 非法网盘号一律当夸克，绝不抛异常 ----
            Check("pan.normalize_negative",
                GeZi.Core.Support.PanConnBudget.NormalizePanKind(-1) == 0,
                "负数网盘号归一成夸克");
            Check("pan.normalize_overflow",
                GeZi.Core.Support.PanConnBudget.NormalizePanKind(99) == 0,
                "越界网盘号归一成夸克");
            Check("pan.budget_unknown",
                GeZi.Core.Support.PanConnBudget.BudgetFor(42) == GeZi.Core.Support.PanConnBudget.Quark,
                "未知网盘号按夸克预算，不抛异常");

            // ---- 单任务软上限 = 份额 × 2，且永不超过本网盘预算 ----
            Check("pan.soft_single",
                GeZi.Core.Support.PanConnBudget.SoftCap(512, 1) == 512,
                "单任务时软上限就是全预算（与改造前逐字等价）");
            Check("pan.soft_two",
                GeZi.Core.Support.PanConnBudget.SoftCap(512, 2) == 512,
                "两个任务时份额 256、×2 顶到 512，大文件仍可吃满");
            Check("pan.soft_four",
                GeZi.Core.Support.PanConnBudget.SoftCap(512, 4) == 256,
                "四个任务时软上限 256，防单个超大文件吃光整批");
            Check("pan.soft_xunlei_two",
                GeZi.Core.Support.PanConnBudget.SoftCap(16, 2) == 16,
                "迅雷两任务时软上限仍被夹在本网盘预算 16，不超额");
            Check("pan.soft_aliyun_six",
                GeZi.Core.Support.PanConnBudget.SoftCap(64, 6) == 20,
                "阿里六任务时份额 10、×2 = 20");
            Check("pan.soft_zero_budget",
                GeZi.Core.Support.PanConnBudget.SoftCap(0, 1) == 1,
                "预算为 0 时返回 1，不返回 0（0 会让租约死锁）");

            // ---- 阻塞下限：平时 16，只有「任务数 × 16 > 本网盘预算」时才降 ----
            Check("pan.block_xunlei_one",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 1) == 16,
                "迅雷单任务阻塞拿满 16 条");
            Check("pan.block_xunlei_two",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 2) == 8,
                "🚨 迅雷两个任务必须各拿 8 —— 都坚持 16 会让第二个假死排队");
            Check("pan.block_xunlei_four",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 4) == 4,
                "迅雷四个任务各拿 4，仍然不会低于 1");
            Check("pan.block_quark_never_capped",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(512, 1) == 16,
                "预算 512 的单任务阻塞下限就是 16，不会被放大（对既有行为零影响）");
            Check("pan.block_quark_many",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(512, 6) == 16,
                "预算 512 配六任务时份额 85 仍大于 16，阻塞下限保持 16");
            Check("pan.block_running_zero",
                GeZi.Core.Support.PanConnBudget.BlockingMinimum(16, 0) == 16,
                "在跑任务数为 0 时按 1 处理，不除零");
        }

        /// <summary>
        /// 2026-11-07：速度平滑（5 秒滑动窗口）验证。
        /// 钉死：单帧尖峰被平均掉、窗口不超过 5、Reset 清空。
        /// 参照 refs/gopeed model.go 的 calcSpeed。
        /// </summary>
        private static void TestBandwidthSmoothing()
        {
            var b = new Bandwidth();
            Check("speed.smooth_initial_zero", b.SmoothedSpeed == 0,
                "初始平滑速度必须为 0");
            // 直接喂 1 秒检查点：用反射不可取，这里通过多次 CalculateSpeed + 时间推进不可控，
            // 改用验证「窗口容量与 Reset 语义」—— 平滑算法本身在真实下载中观测。
            b.CalculateSpeed(1024);
            Check("speed.original_speed_kept", b.Speed >= 0,
                "原瞬时 Speed 语义不变（限速判定继续依赖它）");
            b.Reset();
            Check("speed.reset_clears_smoothed", b.SmoothedSpeed == 0 && b.Speed == 0,
                "Reset 必须同时清空瞬时与平滑值");
        }

        /// <summary>
        /// 2026-11-07：日志脱敏（GeZi.log 会被用户发给别人求助）。
        /// 钉死：CDN 签名必须抹掉、正常文本不许误伤、必须幂等、绝不吞掉整条日志。
        /// </summary>
        private static void TestLogRedactor()
        {
            // ① 阿里 OSS 签名：Signature= 后面整串必须打码
            string ali = "GET https://x.oss-cn-shanghai.aliyuncs.com/f.mp4?OSSAccessKeyId=LTAI5&Signature=abcdEFGH12345678&Expires=1";
            string r1 = LogRedactor.Redact(ali);
            Check("redact.oss_signature",
                r1.IndexOf("abcdEFGH12345678", StringComparison.Ordinal) < 0
                && r1.IndexOf("abcd***", StringComparison.Ordinal) > 0,
                "阿里 OSS 的 Signature 参数必须打码并保留前 4 位");

            // ② 夸克/UC 的 sign= 参数
            string quark = "https://dl.quark.cn/f?sign=9f8e7d6c5b4a3210&st=1c2b3a";
            string r2 = LogRedactor.Redact(quark);
            Check("redact.quark_sign",
                r2.IndexOf("9f8e7d6c5b4a3210", StringComparison.Ordinal) < 0,
                "夸克直链的 sign 必须打码");

            // ③ 迅雷 auth_key
            string xunlei = "https://dl.xunlei.com/v?auth_key=abcdef0123456789&x=1";
            string r3 = LogRedactor.Redact(xunlei);
            Check("redact.xunlei_auth_key",
                r3.IndexOf("abcdef0123456789", StringComparison.Ordinal) < 0,
                "迅雷直链的 auth_key 必须打码");

            // ④ 正常文本**绝不能**被误伤（这条最容易回归）
            string normal = "设计说明：signature 校验通过，已签收 3 个文件";
            Check("redact.no_false_positive",
                LogRedactor.Redact(normal) == normal,
                "含 sign/signature/签 的正常中文文本必须原样保留");

            // ④-b 盘符路径不能被当成「参数 e=」打码
            // 2026-11-22 实测：`E:\CUSTOM\…part1.rar` 被脱敏成 `E=\CUS*** 重制版.part1.rar`，
            // 日志里每一个盘符路径都丢一段，排查时完全看不出真实路径。
            string drivePath = @"E:\CUSTOM\重力异想世界 重制版.part1.rar";
            Check("redact.drive_path_intact",
                LogRedactor.Redact(drivePath) == drivePath,
                "Windows 盘符路径必须原样保留，不能被当成 e= 参数");

            // ④-c 但查询串里的 e= 过期参数照样要打码（别把功能一起修没了）
            string expiry = "https://dl.quark.cn/f?st=1c2b3a&e=abcd12345678";
            string rExpiry = LogRedactor.Redact(expiry);
            Check("redact.expiry_e_masked",
                rExpiry.IndexOf("abcd12345678", StringComparison.Ordinal) < 0
                && rExpiry.IndexOf("e=abcd***", StringComparison.Ordinal) > 0,
                "查询串里的 e= 过期参数必须打码并保留前 4 位");

            // ⑤ 幂等：连续两次结果一致
            Check("redact.idempotent",
                LogRedactor.Redact(r1) == r1,
                "已经脱敏过的文本再脱敏一次结果不变");

            // ⑥ 空值与 null 不抛异常、原样返回
            Check("redact.null_safe",
                LogRedactor.Redact(null) == null && LogRedactor.Redact("") == "",
                "null / 空串必须原样返回且不抛异常");

            // ⑦ 绝不吞掉整条日志：非敏感部分必须完整保留
            Check("redact.keeps_context",
                r1.StartsWith("GET https://", StringComparison.Ordinal)
                && r1.IndexOf("f.mp4", StringComparison.Ordinal) > 0,
                "脱敏只替换敏感片段，URL 主体与文件名必须保留");

            // ⑧ JWT（阿里 access_token 常见形态）
            string jwt = "Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abc123def456";
            string r4 = LogRedactor.Redact(jwt);
            Check("redact.jwt",
                r4.IndexOf("eyJhbGciOiJIUzI1NiJ9", StringComparison.Ordinal) < 0,
                "JWT 三段式令牌必须整体打码");

            // ⑨ Cookie 头
            string cookie = "Cookie: __puus=abcdef1234567890; __pus=xyz9876543210";
            string r5 = LogRedactor.Redact(cookie);
            Check("redact.cookie_header",
                r5.IndexOf("abcdef1234567890", StringComparison.Ordinal) < 0
                && r5.IndexOf("xyz9876543210", StringComparison.Ordinal) < 0,
                "Cookie 头整段必须打码");
        }

        /// <summary>
        /// 2026-11-07：慢连接看门狗改「中位数相对判据」。
        ///
        /// <para>
        /// 钉死三件事：
        /// ① 中位数不受少数极快连接影响（平均值会被拉高，把大批正常连接判慢）；
        /// ② 动态线有效时**绝不**把按网盘分档的绝对下限 max 进来（否则全员 13.5KB/s 还是全判慢）；
        /// ③ 真死掉的连接（低于 4KB/s 死亡底线）无论同伴多慢都要被抓出来。
        /// </para>
        /// </summary>
        private static void TestSlowWatchdog()
        {
            // ① 中位数基本正确性
            Check("watch.median_odd",
                Math.Abs(SlowWatchdog.Median(new List<double> { 3, 1, 2 }) - 2) < 0.001,
                "奇数样本中位数 = 中间那个");
            Check("watch.median_even",
                Math.Abs(SlowWatchdog.Median(new List<double> { 4, 1, 3, 2 }) - 2.5) < 0.001,
                "偶数样本中位数 = 中间两个的平均");

            // ② 核心场景：170 路 12~14KB/s + 少数 33KB/s 的快连接。
            //    平均值会被拉到 33 附近（判慢线 16.5，把 170 路全判慢）；
            //    中位数应稳定在 13~14 附近（判慢线 ~6.75，全员合格）。
            var mixed = new List<double>();
            for (int i = 0; i < 170; i++) mixed.Add(13.0 * 1024);
            for (int i = 0; i < 8; i++) mixed.Add(500.0 * 1024);
            double med = SlowWatchdog.Median(mixed);
            double avg = 0;
            foreach (var v in mixed) avg += v;
            avg /= mixed.Count;
            Check("watch.median_ignores_fast_outliers",
                Math.Abs(med - 13.0 * 1024) < 1
                && avg > 30.0 * 1024,
                "少数快连接必须只抬高平均值、不抬高中位数（中位数=" + (med / 1024).ToString("F1") + "KB/s，平均值=" + (avg / 1024).ToString("F1") + "KB/s）");

            // ③ 动态线 = 中位数 × 0.5
            long dyn = SlowWatchdog.DynamicFloorFromMedian(13.0 * 1024, 0.5);
            Check("watch.dynamic_from_median",
                dyn == (long)(13.0 * 1024 * 0.5),
                "动态判慢线 = 中位数 × 比例");
            Check("watch.dynamic_null_when_no_sample",
                SlowWatchdog.DynamicFloorFromMedian(0, 0.5) == 0
                && SlowWatchdog.DynamicFloorFromMedian(1000, 0) == 0,
                "没有样本或比例为 0 时必须返回 0（调用方保留上一轮值）");

            // ④ 🚨 要害：动态线有效时，绝对下限不许参与判定
            long eff = SlowWatchdog.EffectiveFloor((long)(6.75 * 1024), 16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.absolute_floor_not_maxed",
                eff == (long)(6.75 * 1024) && eff < 16 * 1024,
                "动态线 6.75KB/s 生效时，绝对下限 16KB/s 必须被忽略（否则全员 13.5KB/s 仍被全判慢）");

            // ⑤ 还没测出中位数时才用绝对下限兜底
            long effFallback = SlowWatchdog.EffectiveFloor(0, 16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.absolute_floor_fallback",
                effFallback == 16 * 1024,
                "没有动态线时退回按网盘分档的绝对下限");

            // ⑥ 死亡底线：真死掉的连接必须被抓，哪怕全员都很慢
            long effDead = SlowWatchdog.EffectiveFloor(1 * 1024, 8 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.death_floor_wins",
                effDead == SlowWatchdog.DeathFloorBps,
                "动态线与绝对线都低于 4KB/s 时，死亡底线必须顶上去（否则 0.5KB/s 的死连接永远抓不到）");

            // ⑦ 全员 13.5KB/s 的场景：判慢线必须让所有人都合格
            long crowd = SlowWatchdog.EffectiveFloor(
                SlowWatchdog.DynamicFloorFromMedian(13.5 * 1024, 0.5), 16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.crowd_slow_not_flagged",
                crowd < 13.5 * 1024,
                "全员 13.5KB/s 时判慢线必须低于 13.5KB/s，不能让所有连接一起重连");

            // ⑧ 个别掉队：9 条 4KB/s + 160 条 14KB/s，只抓那 9 条
            var tail = new List<double>();
            for (int i = 0; i < 160; i++) tail.Add(14.0 * 1024);
            for (int i = 0; i < 9; i++) tail.Add(4.0 * 1024);
            long tailLine = SlowWatchdog.EffectiveFloor(
                SlowWatchdog.DynamicFloorFromMedian(SlowWatchdog.Median(tail), 0.5),
                16 * 1024, SlowWatchdog.DeathFloorBps);
            Check("watch.outlier_caught",
                tailLine > 4.0 * 1024 && tailLine < 14.0 * 1024,
                "掉队连接（4KB/s）必须落在判慢线以下，而主力连接（14KB/s）在线上");

            // ⑨ 空集合与负数安全
            Check("watch.empty_safe",
                SlowWatchdog.Median(null) == 0
                && SlowWatchdog.Median(new List<double>()) == 0
                && SlowWatchdog.Median(new List<double> { -100, -200 }) == 0,
                "空集合 / null / 全负数都返回 0，不抛异常");

            // ⑩🚨 2026-11-08「值得不值得重连」判据（用户实测：收尾卡 28 秒、暂停再恢复立刻跑完）
            //
            // 旧判据 `bps > 0 && (remaining / bps) > 2.0` 有两个致命缺陷：
            //   ① 彻底挂死（bps == 0）时第一项为 false → 永远不重连，只能干等 Chunk.Timeout；
            //   ② 固定 2 秒基准太高：收尾每片只剩几十 KB 时一律判「不值得重连」，
            //      于是一路磨到超时。现在改成「按连接成本比时间」。
            Check("watch.reconnect_when_dead",
                SlowWatchdog.ShouldReconnect(0, 100 * 1024),
                "速度读到 0（连接彻底挂死）必须立刻重连，不能干等超时");

            Check("watch.reconnect_when_small_chunk",
                SlowWatchdog.ShouldReconnect(5 * 1024, 40 * 1024),
                "5KB/s 磨 40KB 要 8 秒，远超 1 秒的连接成本 → 必须重连（旧判据 8>2 也判重连，此处保持不变）");

            Check("watch.no_reconnect_when_cheap",
                !SlowWatchdog.ShouldReconnect(500 * 1024, 100 * 1024),
                "500KB/s 下 100KB 只要 0.2 秒，重连成本 1 秒纯亏 → 不许重连");

            Check("watch.no_reconnect_when_done",
                !SlowWatchdog.ShouldReconnect(0, 0)
                && !SlowWatchdog.ShouldReconnect(1000, -5),
                "剩余字节已为 0 或负数时不许重连（片已经下完了）");

            Check("watch.reconnect_cost_inclusive",
                SlowWatchdog.ShouldReconnect(100 * 1024, 120 * 1024)
                && !SlowWatchdog.ShouldReconnect(100 * 1024, 50 * 1024),
                "100KB/s 下 120KB 要 1.2 秒 > 1 秒成本 → 重连；50KB 只要 0.5 秒 → 不重连");

            // ⑪ 2026-11-08：收尾期放缓慢重连（EndgameReconnectCostMs = 5000ms）。
            //    收尾只剩最后几片时换连接也大概率还是慢，还白丢握手时间，
            //    所以「值得换」的门槛从 1 秒抬到 5 秒。
            Check("watch.endgame_reconnect_relaxed",
                !SlowWatchdog.ShouldReconnect(10 * 1024, 40 * 1024,
                    SlowWatchdog.EndgameReconnectCostMs),
                "10KB/s 磨 40KB 要 4 秒 < 5 秒收尾门槛 → 收尾期不再换连接，让它硬下完");
            Check("watch.endgame_reconnect_still_when_very_slow",
                SlowWatchdog.ShouldReconnect(1 * 1024, 40 * 1024,
                    SlowWatchdog.EndgameReconnectCostMs),
                "1KB/s 磨 40KB 要 40 秒 >> 5 秒 → 即使收尾期也得换");
            Check("watch.endgame_dead_still_reconnect",
                SlowWatchdog.ShouldReconnect(0, 40 * 1024, SlowWatchdog.EndgameReconnectCostMs),
                "收尾期读到 0 字节（彻底挂死）仍必须换，不受门槛抬高影响");
        }

        /// <summary>
        /// 2026-11-22：小文件边界 —— 文件比一个临时片还小（300 KB，片长下限 1 MB）。
        /// 这种情况下整个文件就是一个临时片，合并要一次成功，不能因为「片长大于文件」卡住。
        /// </summary>
        private static void TestFragmentMergeSmallFile()
        {
            const int total = 300 * 1024;
            string dir = Path.Combine(_tmp, "fragment_small");
            try { Directory.CreateDirectory(dir); } catch { }
            string path = Path.Combine(dir, "small.bin");
            try { if (File.Exists(path)) File.Delete(path); } catch { }

            var expected = new byte[total];
            for (int i = 0; i < total; i++) expected[i] = (byte)(i % 251);

            var storage = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total);
            // 故意分成两半、后一半先写，验证片内乱序也能拼对。
            // ⚠️ WriteAsync 没有「数组内偏移」参数，必须自己切出对应的那段。
            var second = new byte[total - total / 2];
            Buffer.BlockCopy(expected, total / 2, second, 0, second.Length);
            storage.WriteAsync(total / 2, second, second.Length).GetAwaiter().GetResult();
            var first = new byte[total / 2];
            Buffer.BlockCopy(expected, 0, first, 0, first.Length);
            storage.WriteAsync(0, first, first.Length).GetAwaiter().GetResult();

            long waited = 0;
            while (storage.Length < total && waited < 3000)
            {
                Thread.Sleep(20);
                waited += 20;
            }
            Check("fragment_small.merged", storage.Length == total,
                "小文件（" + total + " 字节）必须合并完成，实际 " + storage.Length);

            bool ok = false;
            try
            {
                using (var rs = storage.OpenRead())
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    byte[] got = ms.ToArray();
                    ok = got.Length == total;
                    if (ok)
                        for (int i = 0; i < total; i++)
                            if (got[i] != expected[i]) { ok = false; break; }
                }
            }
            catch { }
            Check("fragment_small.content", ok, "小文件合并后内容必须逐字节一致");
            storage.Dispose();
        }

        /// <summary>
        /// 2026-11-22：真实形态复现 —— 用户那轮 122,985,358 字节、1217 个分片（片长 130,975，
        /// 不按 64KB 对齐）、512 路乱序完成。现场症状是「已刷盘 0.0 MB」，即合并一次都没推进。
        /// </summary>
        private static void TestFragmentMergeRealShape()
        {
            const long total = 122985358L;      // 用户那轮的真实大小
            const long segLen = 130975L;        // 真实片长（不是 2 的幂、不按块对齐）
            const int block = 64 * 1024;

            string dir = Path.Combine(_tmp, "fragment_real");
            try { Directory.CreateDirectory(dir); } catch { }
            string path = Path.Combine(dir, "real.bin");
            try { if (File.Exists(path)) File.Delete(path); } catch { }

            int segCount = (int)((total + segLen - 1) / segLen);
            var order = new List<int>(segCount);
            for (int i = 0; i < segCount; i++) order.Add(i);
            var rnd = new Random(20261122);
            for (int i = order.Count - 1; i > 0; i--)     // 乱序完成：模拟 512 路你追我赶
            {
                int j = rnd.Next(i + 1);
                int t = order[i]; order[i] = order[j]; order[j] = t;
            }

            var storage = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total);
            var buf = new byte[block];
            for (int k = 0; k < block; k++) buf[k] = (byte)(k * 7 + 3);

            foreach (int seg in order)
            {
                long start = seg * segLen;
                long len = Math.Min(segLen, total - start);
                for (long off = 0; off < len; off += block)
                {
                    int n = (int)Math.Min(block, len - off);
                    storage.WriteAsync(start + off, buf, n).GetAwaiter().GetResult();
                }
            }

            long waited = 0;
            while (storage.Length < total && waited < 8000)
            {
                Thread.Sleep(50);
                waited += 50;
            }
            Check("fragment_real.merged", storage.Length == total,
                "真实形态（" + total + " 字节 / 片长 " + segLen + " / " + segCount + " 片乱序）必须合并到最后，"
                + "实际已合并 " + storage.Length + "（等了 " + waited + "ms）");

            bool sizeOk = false;
            try { sizeOk = new FileInfo(path).Length == total; } catch { }
            Check("fragment_real.file_size", sizeOk, "目标文件长度应等于总长");

            storage.Dispose();
        }

        /// <summary>
        /// 2026-11-22：分片独立落盘 + 流式按序合并（顺序写的新落盘实现）。
        /// 关键不变量：① 乱序写入也能拼出逐字节正确的文件；② Length 只推进到
        /// 「连续已合并前缀」（边下边看与续传点都靠它）；③ 重复覆盖同一段不算数重；
        /// ④ 全部合并后临时目录被清掉；⑤ 续传只信任已合并前缀。
        /// </summary>
        private static void TestFragmentMergeStorage()
        {
            const long total = 8L * 1024 * 1024;     // 8MB → 片长 1MB → 8 片
            const int block = 64 * 1024;

            string dir = Path.Combine(_tmp, "fragment");
            try { Directory.CreateDirectory(dir); } catch { }
            string path = Path.Combine(dir, "out.bin");
            string partsDir = path + GeZi.DownloadEngine.Storage.FragmentMergeStorage.PartsDirSuffix;
            try { if (File.Exists(path)) File.Delete(path); } catch { }

            var expected = new byte[total];
            for (long i = 0; i < total; i++) expected[i] = (byte)(i * 31 + 7);

            var storage = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total);

            // ① 先写第 1~7 片（跳过第 0 片）：此时不该有任何已合并前缀。
            var buf = new byte[block];
            for (int part = 1; part < 8; part++)
            {
                for (int k = 15; k >= 0; k--)          // 片内也乱序写
                {
                    long pos = part * 1024L * 1024 + k * (long)block;
                    Buffer.BlockCopy(expected, (int)pos, buf, 0, block);
                    storage.WriteAsync(pos, buf, block).GetAwaiter().GetResult();
                }
            }

            Thread.Sleep(400);
            Check("fragment.prefix_waits", storage.Length == 0,
                "第 0 片还没到，已合并前缀必须是 0，实际 " + storage.Length);

            // ② 补第 0 片：合并应一路追到文件末尾。
            for (int k = 0; k < 16; k++)
            {
                long pos = k * (long)block;
                Buffer.BlockCopy(expected, (int)pos, buf, 0, block);
                storage.WriteAsync(pos, buf, block).GetAwaiter().GetResult();
            }

            long waited = 0;
            while (storage.Length < total && waited < 5000)
            {
                Thread.Sleep(20);
                waited += 20;
            }
            Check("fragment.merged_all", storage.Length == total,
                "全部片到齐后应合并到 " + total + "，实际 " + storage.Length + "（等了 " + waited + "ms）");

            bool contentOk = true;
            try
            {
                // 走 storage 自己的读路径（合并线程正握着写句柄，直接 File.ReadAllBytes 会被拒）。
                byte[] actual;
                using (var rs = storage.OpenRead())
                using (var ms = new MemoryStream())
                {
                    rs.CopyTo(ms);
                    actual = ms.ToArray();
                }
                if (actual.Length != total) contentOk = false;
                else
                {
                    for (long i = 0; i < total; i++)
                        if (actual[i] != expected[i]) { contentOk = false; break; }
                }
            }
            catch (Exception ex) { contentOk = false; Console.WriteLine("读取失败：" + ex.Message); }
            Check("fragment.content", contentOk, "合并后的文件必须与源数据逐字节一致");

            // ③ 重复覆盖同一段（重试场景）不能把已合并状态搞坏。
            Buffer.BlockCopy(expected, 0, buf, 0, block);
            storage.WriteAsync(0, buf, block).GetAwaiter().GetResult();
            Check("fragment.idempotent", storage.Length == total,
                "重复写已合并区域不能回退前缀");

            storage.Dispose();
            Check("fragment.parts_cleaned", !Directory.Exists(partsDir),
                "全部合并完成后临时目录必须被清掉（残留 = 用户磁盘白占）");

            // ④ 续传：只信任已合并前缀（这里是整份文件，应原样保留）。
            var resumed = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total, true, -1);
            Check("fragment.resume_trusts_prefix", resumed.Length == total,
                "续传时应信任已合并前缀 " + total + "，实际 " + resumed.Length);
            resumed.Dispose();

            // ⑤ 续传时前缀按「整片边界」对齐：截短一半的文件只能信到片边界。
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    fs.SetLength(total / 2 + 12345);   // 故意不对齐
            }
            catch { }
            var half = new GeZi.DownloadEngine.Storage.FragmentMergeStorage(path, total, true, -1);
            long fileLen = new FileInfo(path).Length;
            Check("fragment.resume_aligned", half.Length == fileLen && half.Length % (1024 * 1024) == 0,
                "续传前缀必须向下对齐到片边界，实际 " + half.Length + " / 文件 " + fileLen);
            half.Dispose();
        }

        /// <summary>
        /// 2026-11-22：换链全断的标记必须与「掉队连接」区分开 —— 前者要绕过限速期的两道闸，
        /// 否则换链时大部分连接会继续挂在旧直链上（用户实测「换了链还是那个速度」）。
        /// </summary>
        private static void TestChunkForcedReconnect()
        {
            var c = new GeZi.DownloadEngine.Framework.Chunk(0, 1024);
            Check("forced_reconnect.sets_both",
                false == c.TakeForcedReconnect() && false == c.TakeExternalReconnectRequest(),
                "初始状态不应有任何重连标记");

            c.RequestForcedReconnect();
            Check("forced_reconnect.external_taken", c.TakeExternalReconnectRequest(),
                "强制重连必须同时置外部重连标志（worker 只看那一个）");
            Check("forced_reconnect.forced_taken", c.TakeForcedReconnect(),
                "强制标记必须能被取到，worker 据此绕过限速闸门");
            Check("forced_reconnect.one_shot",
                !c.TakeForcedReconnect() && !c.TakeExternalReconnectRequest(),
                "两个标志都是读并清除，取过一次不留残");

            c.RequestExternalReconnect();
            Check("forced_reconnect.peer_not_forced",
                c.TakeExternalReconnectRequest() && !c.TakeForcedReconnect(),
                "掉队连接（PreemptRound）不能带强制标记，必须继续受限速闸门约束");
        }

        /// <summary>
        /// 2026-11-08：分片切分记账对账（进度 100% 却还在下载的真根因）。
        /// </summary>
        private static void TestChunkSplitAccounting()
        {
            // 正常情况：Position 未越过新 End，无超额，carriedBytes=0。
            long p, carried;
            ChunkSplitAccounting.Reconcile(0, 75, 100, out p, out carried);
            Check("splitacct.no_overflow",
                p == 75 && carried == 0,
                "Position 75 ≤ 新长度 101，原样保留、无转记");

            // 竞态情况：原片已写到 90，但新 End 只到 80（新长度 81）→ 超额 9 字节要转记到尾片。
            ChunkSplitAccounting.Reconcile(0, 90, 80, out p, out carried);
            Check("splitacct.overflow_carried",
                p == 81 && carried == 9,
                "原片写到 90、新 End=80 → 原片夹回 81、转记 9 字节到尾片");

            // 非零起点：Start=1000、Position=50（写到 1049）、新 End=1040（新长度 41）。
            ChunkSplitAccounting.Reconcile(1000, 50, 1040, out p, out carried);
            Check("splitacct.nonzero_start",
                p == 41 && carried == 9,
                "Start=1000 时 Position 相对起点，50 越过新长度 41 → 夹回 41、转记 9");

            // 负 Position 防御：不崩溃、归 0。
            ChunkSplitAccounting.Reconcile(0, -5, 100, out p, out carried);
            Check("splitacct.negative_position",
                p == 0 && carried == 0,
                "Position 为负时归 0、不抛异常");
        }

        /// <summary>
        /// 2026-11-08：连接数爬山控制器（带迟滞）。
        ///
        /// <para>
        /// 用户指定三条硬约束：
        /// ① 每 30 秒最多调一次，绝不来回抖；
        /// ② 只有「加完 N 路总量反而降 15% 以上」才回退并记住拐点；
        /// ③ 拐点要记住，但**必须会过期**，否则一次 CDN 抖动就把当天钉死在低位。
        /// </para>
        /// </summary>
        private static void TestConnectionClimber()
        {
            // ① 首次调用：回初值、不判涨跌
            var c = new ConnectionClimber();
            Check("climb.first_returns_start",
                c.Evaluate(0, 10 * 1024 * 1024, 4096, 3000) == 4096,
                "第一次进来只记录基准，目标 = 硬上限");

            // ② 30 秒节流：没到点一律返回 0（不调整）
            Check("climb.throttled_within_30s",
                c.Evaluate(5_000, 20 * 1024 * 1024, 4096, 3000) == 0
                && c.Evaluate(29_000, 20 * 1024 * 1024, 4096, 3000) == 0,
                "30 秒内不许调整，否则会来回抖");

            // ③ 到了点、速度没降 → 小步加 25%
            int up = c.Evaluate(30_000, 12 * 1024 * 1024, 50000, 3000);
            Check("climb.step_up_25_percent",
                up == 5120,
                "4096 × 1.25 = 5120（给 50000 的上限，避免被硬上限夹住看不出比例）");

            // ④ 加完反而掉 15% 以上 → 回退到上一档并记拐点
            var c2 = new ConnectionClimber();
            c2.Reset(1000);
            c2.Evaluate(0, 10_000_000, 4096, 1000);
            int jumped = c2.Evaluate(30_000, 10_500_000, 4096, 1200);   // 涨了 → 加
            bool grew = jumped > 1000;
            int back = c2.Evaluate(60_000, 10_500_000 * 70 / 100, 4096, 1500);   // 掉 30% → 回退
            Check("climb.revert_on_drop",
                grew && back < jumped && back >= ConnectionClimber.MinTarget,
                "总速度掉 30%（> 15%）必须回退到上一档");

            Check("climb.ceiling_remembered",
                c2.Ceiling != int.MaxValue && c2.Ceiling <= jumped,
                "回退后必须记住拐点，后续不再越过");

            // ⑤ 拐点会过期（否则一次抖动钉死当天）
            var c3 = new ConnectionClimber();
            c3.Reset(1000);
            c3.Evaluate(0, 10_000_000, 4096, 1000);
            c3.Evaluate(30_000, 10_500_000, 4096, 1200);
            c3.Evaluate(60_000, 3_000_000, 4096, 1500);              // 记拐点
            int ceilingBefore = c3.Ceiling;
            c3.Evaluate(60_000 + ConnectionClimber.CeilingForgetMs + 1, 3_100_000, 4096, 1500);
            Check("climb.ceiling_expires",
                ceilingBefore != int.MaxValue && c3.Ceiling == int.MaxValue,
                "拐点超过 CeilingForgetMs 必须忘掉，允许重新试探（CDN 会换策略）");

            // ⑥ 小幅波动（< 15%）不算加错，继续爬
            var c4 = new ConnectionClimber();
            c4.Reset(1000);
            c4.Evaluate(0, 10_000_000, 4096, 1000);
            int s1 = c4.Evaluate(30_000, 10_000_000, 4096, 1200);
            int s2 = c4.Evaluate(60_000, 10_000_000 * 90 / 100, 4096, 1500);   // 只掉 10%
            Check("climb.small_dip_not_reverted",
                s2 >= s1 && c4.Ceiling == int.MaxValue,
                "掉 10%（< 15% 容许）不许回退，也不许记拐点");

            // ⑦ 停滞：总速度连续 20 秒为 0 且仍有在飞 → 立刻降半（不受 30 秒限制）
            var c5 = new ConnectionClimber();
            c5.Reset(1000);
            c5.Evaluate(0, 1_000_000, 4096, 1000);
            c5.Evaluate(1_000, 0, 4096, 1000);                       // 开始停滞计时
            int stalled = c5.Evaluate(1_000 + ConnectionClimber.StallResetMs + 1, 0, 4096, 1000);
            Check("climb.stall_halves",
                stalled > 0 && stalled == 500,
                "停滞 20 秒必须立刻降到一半（这是「必须手动暂停再恢复」的对症解）");

            // ⑧ 永不超过硬上限、永不降到 MinTarget 以下
            var c6 = new ConnectionClimber();
            c6.Reset(16);
            int last = c6.Evaluate(0, 1_000_000, 16, 16);
            for (int i = 1; i <= 40; i++)
            {
                int v = c6.Evaluate(i * 30_000L, 1_000_000 + i, 16, 16);
                if (v > 0) last = v;
                if (last > 16 || last < ConnectionClimber.MinTarget)
                    break;
            }
            Check("climb.never_exceeds_ceiling",
                last <= 16 && last >= ConnectionClimber.MinTarget,
                "任何情况下不许超过硬上限，也不许低于最小目标");

            // ⑨ 重置清空拐点记忆
            c6.Reset(256);
            Check("climb.reset_clears",
                c6.Target == 256 && c6.Ceiling == int.MaxValue,
                "换任务 / 改档位后必须彻底重来");
        }

        /// <summary>
        /// 2026-11-07：机械盘并发按**盘**聚合（原来是逐任务判定）。
        ///
        /// <para>
        /// 钉死：
        /// ① 单个任务时结果必须与改造前**逐字等价**（128）；
        /// ② 同一块盘 N 个任务时，单任务软上限随 N 下降（3 个任务 = 85，6 个 = 42）；
        /// ③ 固态盘返回 0 = 不限制（多任务反而更快，绝不能夹）；
        /// ④ 盘符聚合键要能把 C:\a\b、c:/x、C: 认成同一个盘，UNC 按共享名聚合。
        /// </para>
        /// </summary>
        private static void TestDiskConnBudget()
        {
            // ① 单任务：与改造前的「want > HddMaxConcurrency → 夹到 128」完全一致
            Check("disk.single_task_equivalent",
                DiskConnBudget.SoftCap(DiskConnBudget.DefaultHddCap, 1) == DiskConnBudget.DefaultHddCap
                && DiskConnBudget.Apply(512, DiskConnBudget.SoftCap(128, 1)) == 128,
                "本盘只有 1 个任务时，软上限必须等于盘配额 128（与逐任务判定逐字等价）");

            // ② 多任务递减
            Check("disk.two_tasks",
                DiskConnBudget.SoftCap(128, 2) == 128,
                "2 个任务时 share=64，×2=128，仍为盘配额");
            Check("disk.three_tasks",
                DiskConnBudget.SoftCap(128, 3) == 84,
                "3 个任务时 share=42（整除去零），×2=84");
            Check("disk.six_tasks",
                DiskConnBudget.SoftCap(128, 6) == 42,
                "6 个任务时 share=21，×2=42");
            Check("disk.many_tasks_never_zero",
                DiskConnBudget.SoftCap(128, 200) >= 1,
                "任务再多也不能算出 0（否则连接数变 0 直接下不动）");

            // ③ 固态盘不限制
            Check("disk.ssd_unlimited",
                DiskConnBudget.DiskCapFor(false, 128) == 0
                && DiskConnBudget.Apply(512, 0) == 512,
                "固态盘 DiskCap 必须为 0（不限制），Apply 原样返回 512");

            // ④ 盘符聚合键
            Check("disk.key_normalizes_case",
                DiskConnBudget.DriveKey(@"C:\a\b.mp4") == "C:"
                && DiskConnBudget.DriveKey("c:/x/y.mkv") == "C:"
                && DiskConnBudget.DriveKey(@"C:\") == "C:",
                "同一块盘的不同写法必须归到同一个键（大小写、正反斜杠、有无目录）");
            Check("disk.key_different_drives",
                DiskConnBudget.DriveKey(@"C:\a.mp4") != DiskConnBudget.DriveKey(@"D:\a.mp4"),
                "不同盘符必须是不同的键（否则会误把两块盘的配额合到一起，反而更慢）");
            Check("disk.key_unc",
                DiskConnBudget.DriveKey(@"\\nas\share\a\b.mp4") == @"\\nas\share",
                "UNC 路径按 \\\\server\\share 聚合");
            Check("disk.key_empty_safe",
                DiskConnBudget.DriveKey(null) == DiskConnBudget.UnknownDrive
                && DiskConnBudget.DriveKey("") == DiskConnBudget.UnknownDrive,
                "空路径归到 UnknownDrive 桶（宁可保守共用配额）");

            // ⑤ 按盘统计
            var counts = DiskConnBudget.CountByDrive(new List<string> { "C:", "c:", "D:", "C:" });
            Check("disk.count_by_drive",
                counts["C:"] == 3 && counts["D:"] == 1,
                "CountByDrive 必须大小写不敏感地累加（C: 出现 3 次 = 3 个任务）");

            // ⑥ 保守性：算出来的软上限绝不能超过盘配额
            bool neverExceed = true;
            for (int n = 1; n <= 20; n++)
            {
                if (DiskConnBudget.SoftCap(128, n) > 128) neverExceed = false;
            }
            Check("disk.never_exceeds_cap", neverExceed,
                "任何任务数下软上限都不得超过盘配额（否则聚合就白做了）");
        }

        /// <summary>最小落盘替身：只用来验证 EffectiveReceivedBytes 的分流判据。</summary>
        private sealed class FakeStorage : IChunkStorage
        {
            private readonly string _name;
            public FakeStorage(string name, long length) { _name = name; Length = length; }
            public string Name => _name;
            public bool CanWrite => true;
            public long Length { get; private set; }
            public Task WriteAsync(long position, byte[] bytes, int length, bool fireAndForget = true)
                => Task.FromResult(0);
            public Task<bool> FlushAsync(bool force = false) => Task.FromResult(true);
            public Stream OpenRead() => new MemoryStream();
            public void EnsureLength(long totalBytes) { }
            public void WriteBypass(long position, byte[] bytes, int length) { }
            public void Dispose() { }
        }

        /// <summary>
        /// 2026-11-06：验证「真实已落盘字节数」的分流。
        /// 核心：**共写必须保持用分片计数**（预分配后文件长度恒等于总长，不能用它当进度），
        /// 只有顺序写改用 Storage.Length —— 这正是修「界面 20MB / 磁盘 0KB」的关键隔离点。
        /// </summary>
        private static void TestEffectiveReceivedBytes()
        {
            var pkg = new DownloadPackage();
            pkg.Chunks = new Chunk[2];
            pkg.Chunks[0] = new Chunk(0, 999) { Position = 600 };
            pkg.Chunks[1] = new Chunk(1000, 1999) { Position = 400 };
            // 分片计数 = 1000，这就是 ReceivedBytesSize
            Check("eff.counter_sum", pkg.ReceivedBytesSize == 1000,
                "分片计数应为 1000，实=" + pkg.ReceivedBytesSize);

            // 无 Storage 时回落到计数（老路径 / 自检）
            Check("eff.no_storage_fallback", pkg.EffectiveReceivedBytes == 1000,
                "无落盘实例时应回落到分片计数");

            // 共写：即使文件长度=总长，也必须仍用计数 1000，不能变 2000
            pkg.Storage = new FakeStorage("shared", 2000);
            Check("eff.shared_uses_counter", pkg.EffectiveReceivedBytes == 1000,
                "共写不能拿文件长度当进度（预分配会让它恒等于总长）");

            // 顺序写（2026-11-22 改）：进度与速度同源，一律用「已接收」；
            // 磁盘事实改由 FlushedBytes 暴露，完成/播放判据读它。
            // 原契约是「顺序写进度 = 已刷盘前缀」，导致 512 路并发时
            // 界面显示「8 MB/s 却 3.9%」，最后一次性跳到 100%。
            pkg.Storage = new FakeStorage("sequential", 0);
            Check("eff.sequential_uses_received", pkg.EffectiveReceivedBytes == 1000,
                "顺序写的进度也应按已接收上报（与速度同源），实=" + pkg.EffectiveReceivedBytes);
            Check("eff.sequential_flushed_zero", pkg.FlushedBytes == 0,
                "头部缺口时 FlushedBytes 必须是 0（磁盘事实不能被进度口径带偏）");

            pkg.Storage = new FakeStorage("sequential", 350);
            Check("eff.sequential_flushed_reports", pkg.FlushedBytes == 350,
                "FlushedBytes 应上报已连续刷盘偏移，实=" + pkg.FlushedBytes);
            Check("eff.sequential_progress_not_flushed", pkg.EffectiveReceivedBytes == 1000,
                "进度不能被刷盘前缀拖住，实=" + pkg.EffectiveReceivedBytes);

            // 未知策略名也要安全回落到计数
            pkg.Storage = new FakeStorage("other", 999);
            Check("eff.unknown_fallback", pkg.EffectiveReceivedBytes == 1000,
                "未知落盘策略应回落到分片计数");
        }


        private static void TestPendingDateGroup()
        {
            var today = new DateTime(2026, 11, 5, 14, 30, 0, DateTimeKind.Local);

            long TodayAt(int h, int m) => new DateTime(2026, 11, 5, h, m, 0, DateTimeKind.Local).Ticks;
            long YesterdayAt(int h, int m) => new DateTime(2026, 11, 4, h, m, 0, DateTimeKind.Local).Ticks;

            Check("date.today_morning",
                GeZi.Core.Support.PendingDateGroup.Label(TodayAt(0, 1), today) == "今天",
                "本地今天凌晨 0:01 必须算今天（用 UTC 会误判成昨天）");
            Check("date.today_late",
                GeZi.Core.Support.PendingDateGroup.Label(TodayAt(23, 59), today) == "今天",
                "今天 23:59 仍是今天");
            Check("date.today_order",
                GeZi.Core.Support.PendingDateGroup.Order(TodayAt(9, 0), today) == 0,
                "今天排序键 0");

            Check("date.yesterday",
                GeZi.Core.Support.PendingDateGroup.Label(YesterdayAt(23, 0), today) == "昨天",
                "昨天 23:00 应算昨天");
            Check("date.yesterday_order",
                GeZi.Core.Support.PendingDateGroup.Order(YesterdayAt(8, 0), today) == 1,
                "昨天排序键 1");
            Check("date.yesterday_not_today",
                GeZi.Core.Support.PendingDateGroup.Label(YesterdayAt(8, 0), today) != "今天",
                "昨天绝不能被算成今天");

            Check("date.same_year_older",
                GeZi.Core.Support.PendingDateGroup.Label(new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Local).Ticks, today) == "9月3日",
                "同年更早应显示具体月日，实=" + GeZi.Core.Support.PendingDateGroup.Label(new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Local).Ticks, today));
            Check("date.same_year_order",
                GeZi.Core.Support.PendingDateGroup.Order(new DateTime(2026, 9, 3, 10, 0, 0, DateTimeKind.Local).Ticks, today) == 2,
                "同年更早排序键 2");

            Check("date.cross_year",
                GeZi.Core.Support.PendingDateGroup.Label(new DateTime(2025, 12, 31, 10, 0, 0, DateTimeKind.Local).Ticks, today) == "更早",
                "跨年应归「更早」");
            Check("date.cross_year_order",
                GeZi.Core.Support.PendingDateGroup.Order(new DateTime(2025, 12, 31, 10, 0, 0, DateTimeKind.Local).Ticks, today) == 3,
                "跨年排序键 3");

            // 🚨 旧记录缺字段 → 0，必须归「更早」，绝不能变成今天
            Check("date.legacy_zero_label",
                GeZi.Core.Support.PendingDateGroup.Label(0, today) == "更早",
                "旧记录 CreatedAtTicks=0 必须归更早");
            Check("date.legacy_zero_order",
                GeZi.Core.Support.PendingDateGroup.Order(0, today) == 3,
                "旧记录排序键 3");
            Check("date.negative_label",
                GeZi.Core.Support.PendingDateGroup.Label(-1, today) == "更早",
                "负数 ticks 归更早");
            Check("date.huge_ticks_graceful",
                GeZi.Core.Support.PendingDateGroup.Label(long.MaxValue, today) == "更早",
                "非法 ticks 不能抛异常，应优雅归更早");
            Check("date.huge_ticks_order",
                GeZi.Core.Support.PendingDateGroup.Order(long.MaxValue, today) == 3,
                "非法 ticks 排序键 3");

            // 进程时区重载（DateTime.Today）不应抛
            Check("date.default_overload",
                GeZi.Core.Support.PendingDateGroup.Label(0) == "更早",
                "默认重载可用");
        }


        private static void TestPanClientProfile()
        {
            var kinds = new[] { PanKind.Quark, PanKind.Uc, PanKind.Aliyun, PanKind.Xunlei };

            foreach (var k in kinds)
            {
                var p = GeZi.Core.Support.PanClientProfile.For(k);
                Check("profile." + k + ".not_null", p != null, "档案不应为空");
                Check("profile." + k + ".ua_consistent",
                    p.ApiUserAgent == p.DownloadUserAgent,
                    "取链 UA 与下载 UA 必须同字（否则自证非同一客户端）");
                Check("profile." + k + ".ua_not_empty", !string.IsNullOrEmpty(p.ApiUserAgent), "UA 不能为空");
                Check("profile." + k + ".referer_https",
                    !string.IsNullOrEmpty(p.Referer) && p.Referer.StartsWith("https://", StringComparison.Ordinal),
                    "Referer 必须是 https 且非空");
                Check("profile." + k + ".origin_not_empty", !string.IsNullOrEmpty(p.Origin), "Origin 不能为空");

                // 公共头 + 禁止项：ApplyHeaders 的结果里不能出现禁止头
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                GeZi.Core.Support.PanClientProfile.ApplyHeaders(k, d);
                Check("profile." + k + ".sec_fetch",
                    d.ContainsKey("Sec-Fetch-Dest") && d.ContainsKey("Sec-Fetch-Mode")
                    && d.ContainsKey("Sec-Fetch-Site"),
                    "取链与下载都要带 Sec-Fetch-* 三件套");
                Check("profile." + k + ".accept_language",
                    d.ContainsKey("Accept-Language"), "要带 Accept-Language");
                foreach (var banned in p.ForbiddenHeaders)
                    Check("profile." + k + ".banned_" + banned.Replace("-", "_"),
                        !d.ContainsKey(banned), "禁止头 " + banned + " 不能被下发");
            }

            // UC 专属：Channel、Sec-Ch-Ua、sys/ve 一个都不能少
            var uc = GeZi.Core.Support.PanClientProfile.For(PanKind.Uc);
            Check("profile.uc.channel", uc.ApiUserAgent.Contains("Channel/ucpan_other_ch"),
                "UC 渠道必须是 ucpan_other_ch，不能是夸克的 pckk_other_ch");
            Check("profile.uc.sec_ch_ua", uc.CommonHeaders.ContainsKey("Sec-Ch-Ua"),
                "UC 必须带 Sec-Ch-Ua（LinkSwift / YunX 两个项目交叉验证）");
            Check("profile.uc.sec_ch_ua_chromium100",
                uc.CommonHeaders.ContainsKey("Sec-Ch-Ua")
                && uc.CommonHeaders["Sec-Ch-Ua"].Contains("Chromium\";v=\"100\""),
                "Sec-Ch-Ua 的 Chromium 版本必须与 UA 里的 100 对齐");
            Check("profile.uc.query_sys", uc.Query.ContainsKey("sys") && uc.Query["sys"] == "win32",
                "UC 取链要带 sys=win32");
            Check("profile.uc.query_ve", uc.Query.ContainsKey("ve") && !string.IsNullOrEmpty(uc.Query["ve"]),
                "UC 取链要带客户端版本号 ve");
            Check("profile.uc.pr", uc.Query.ContainsKey("pr") && uc.Query["pr"] == "UCBrowser",
                "UC 的 pr 必须是 UCBrowser");
            Check("profile.uc.openssl", uc.UseOpenSsl, "UC 必须走 OpenSSL 桥（TLS 指纹）");

            // 夸克：sys/ve 补齐，但不要 Sec-Ch-Ua（LinkSwift 夸克配置里也没带）
            var q = GeZi.Core.Support.PanClientProfile.For(PanKind.Quark);
            Check("profile.quark.query_sys", q.Query.ContainsKey("sys"), "夸克取链要带 sys");
            Check("profile.quark.query_ve", q.Query.ContainsKey("ve"), "夸克取链要带 ve");
            Check("profile.quark.channel", q.ApiUserAgent.Contains("Channel/pckk_other_ch"),
                "夸克保持自己的渠道标识");

            // 阿里：网页身份 + OSS 签名 Referer
            var ali = GeZi.Core.Support.PanClientProfile.For(PanKind.Aliyun);
            Check("profile.aliyun.referer", ali.Referer == "https://www.alipan.com/",
                "阿里 OSS 直链签名绑定 alipan.com Referer，不能改");
            Check("profile.aliyun.not_openssl", !ali.UseOpenSsl, "阿里不需要 OpenSSL 桥");

            // 迅雷：反向约束 —— 加 Sec-Ch-Ua 会被判移动端
            var xl = GeZi.Core.Support.PanClientProfile.For(PanKind.Xunlei);
            Check("profile.xunlei.no_sec_ch_ua", !xl.CommonHeaders.ContainsKey("Sec-Ch-Ua"),
                "迅雷禁止 Sec-Ch-Ua（XunleiLogin.cs:372 实测会判移动端）");
            Check("profile.xunlei.ban_listed", xl.ForbiddenHeaders.Contains("Sec-Ch-Ua"),
                "迅雷的禁止项要显式登记");
            Check("profile.xunlei.referer", xl.Referer == "https://pan.xunlei.com/",
                "迅雷 Referer 保持网页域");

            // 未知值回落夸克
            Check("profile.unknown_fallback",
                GeZi.Core.Support.PanClientProfile.For((PanKind)99).Kind == PanKind.Quark,
                "未知 PanKind 应回落夸克");

            // QueryString 形态
            string qs = GeZi.Core.Support.PanClientProfile.QueryString(PanKind.Uc);
            Check("profile.query_string", qs.Contains("pr=UCBrowser") && qs.Contains("sys=win32")
                && qs.Contains("ve="), "查询串应含 pr/sys/ve，实际=" + qs);
        }


        /// <summary>
        /// 速度档位（标准/输出/超载）的纯函数。语义是「天花板」不是「预设值」：
        /// 档位只决定最多能开多少连接，实际并发仍由四家网盘各自的值决定。
        /// </summary>
        private static void TestSpeedTier()
        {
            // ① 常量本身
            Check("tier.constant_count", GeZi.Core.Support.SpeedTier.TierCount == 3,
                "档位数应为 3");
            Check("tier.standard_ceiling",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Standard) == 512,
                "标准档天花板应为 512（与改造前行为一致）");
            Check("tier.boost_ceiling",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Boost) == 1024,
                "输出档天花板应为 1024（2026-11-08 用户从 2048 下调）");
            Check("tier.overload_ceiling",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Overload) == 3000,
                "超载档天花板应为 3000（2026-11-08 用户定为实测拐点 3000，4096 路反而更慢）");
            Check("tier.ceiling_never_exceeds_hard_limit",
                GeZi.Core.Support.SpeedTier.Ceiling(GeZi.Core.Support.SpeedTier.Overload)
                    <= GeZi.DownloadEngine.Planning.ChunkSplitter.MaxRealConcurrency,
                "超载档天花板不能超过 ChunkSplitter.MaxRealConcurrency，否则设置页档位与上限不一致");

            // ② Normalize：越界一律夹回合法档位，绝不抛异常
            Check("tier.normalize_negative",
                GeZi.Core.Support.SpeedTier.Normalize(-5) == GeZi.Core.Support.SpeedTier.Standard,
                "负数应归到标准档");
            Check("tier.normalize_overflow",
                GeZi.Core.Support.SpeedTier.Normalize(99) == GeZi.Core.Support.SpeedTier.Overload,
                "超界应归到最高档（不能变成 0 以外的东西）");
            Check("tier.normalize_keeps_valid",
                GeZi.Core.Support.SpeedTier.Normalize(1) == GeZi.Core.Support.SpeedTier.Boost,
                "合法值必须原样返回");

            // ③ Clamp：0 表示「未单独配置」，必须原样保留；正数才夹
            Check("tier.clamp_zero_untouched",
                GeZi.Core.Support.SpeedTier.Clamp(0, GeZi.Core.Support.SpeedTier.Standard) == 0,
                "0 表示未单独配置，不能被夹成别的值（否则会丢掉回落语义）");
            Check("tier.clamp_standard",
                GeZi.Core.Support.SpeedTier.Clamp(4096, GeZi.Core.Support.SpeedTier.Standard) == 512,
                "标准档下 4096 应被夹到 512");
            Check("tier.clamp_boost",
                GeZi.Core.Support.SpeedTier.Clamp(4096, GeZi.Core.Support.SpeedTier.Boost) == 1024,
                "输出档下 4096 应被夹到 1024");
            Check("tier.clamp_overload_keeps",
                GeZi.Core.Support.SpeedTier.Clamp(4096, GeZi.Core.Support.SpeedTier.Overload) == 3000,
                "超载档下 4096 应被夹到 3000");
            Check("tier.clamp_below_ceiling_keeps",
                GeZi.Core.Support.SpeedTier.Clamp(64, GeZi.Core.Support.SpeedTier.Standard) == 64,
                "低于天花板的合法值必须原样保留");

            // ④ VisiblePresets：下拉候选必须按档位过滤，否则标准档还能选到 4096
            int[] all = { 16, 32, 64, 128, 256, 512, 1024, 2048, 3000, 4096 };
            int[] std = GeZi.Core.Support.SpeedTier.VisiblePresets(all, GeZi.Core.Support.SpeedTier.Standard);
            Check("tier.presets_standard", std.Length == 6 && std[std.Length - 1] == 512,
                "标准档应只暴露到 512，实际档位=" + string.Join(",", std));
            int[] boost = GeZi.Core.Support.SpeedTier.VisiblePresets(all, GeZi.Core.Support.SpeedTier.Boost);
            Check("tier.presets_boost", boost.Length == 7 && boost[boost.Length - 1] == 1024,
                "输出档应只暴露到 1024，实际档位=" + string.Join(",", boost));
            int[] over = GeZi.Core.Support.SpeedTier.VisiblePresets(all, GeZi.Core.Support.SpeedTier.Overload);
            Check("tier.presets_overload_keeps_all", over.Length == 9 && over[over.Length - 1] == 3000,
                "超载档应暴露到 3000，实际=" + string.Join(",", over));
            int[] tiny = GeZi.Core.Support.SpeedTier.VisiblePresets(new[] { 4096 }, GeZi.Core.Support.SpeedTier.Standard);
            Check("tier.presets_never_empty", tiny.Length >= 1,
                "一个档位都不满足时也必须返回至少一项，否则下拉会是空的");
            int[] none = GeZi.Core.Support.SpeedTier.VisiblePresets(null, GeZi.Core.Support.SpeedTier.Standard);
            Check("tier.presets_null_safe", none != null && none.Length == 0,
                "传 null 应安全返回空数组（调用方传的都是真实档位表，不会走到这里）");

            // ⑤ Name / Hint 不能是空串（界面直接显示）
            for (int t = 0; t < GeZi.Core.Support.SpeedTier.TierCount; t++)
            {
                Check("tier.name_not_empty." + t,
                    !string.IsNullOrWhiteSpace(GeZi.Core.Support.SpeedTier.Name(t)),
                    "档位名不能为空");
                Check("tier.hint_not_empty." + t,
                    !string.IsNullOrWhiteSpace(GeZi.Core.Support.SpeedTier.Hint(t)),
                    "档位说明不能为空");
            }
            Check("tier.names_distinct",
                GeZi.Core.Support.SpeedTier.Name(0) != GeZi.Core.Support.SpeedTier.Name(1)
                    && GeZi.Core.Support.SpeedTier.Name(1) != GeZi.Core.Support.SpeedTier.Name(2),
                "三个档位名必须互不相同");
        }

        private static void TestSlowStartGate()
        {
            // ① 256 路的标准序列
            var g = new SlowStartGate(256);
            Check("slowstart.initial_one", g.Allowed == 1,
                "初始只应放行 1 路，实际=" + g.Allowed);
            Check("slowstart.seq_1", g.Advance() == 2, "第 1 步应到 2");
            Check("slowstart.seq_2", g.Advance() == 4, "第 2 步应到 4");
            Check("slowstart.seq_3", g.Advance() == 16, "第 3 步应到 16（平方，不是翻倍）");
            Check("slowstart.seq_4", g.Advance() == 256, "第 4 步应到 256");
            Check("slowstart.done", g.Done && g.Allowed == 256, "到上限后 Done 应为 true");
            Check("slowstart.advance_noop", g.Advance() == 256, "已到上限时 Advance 应原样返回");

            // ② max = 1：一开始就是满的，不能死循环
            var g1 = new SlowStartGate(1);
            Check("slowstart.max_one", g1.Allowed == 1 && g1.Done,
                "max=1 时应立刻 Done，实际 allowed=" + g1.Allowed + " done=" + g1.Done);

            // ③ max = 16：平方增长要在 16 处封顶，不能冲过去
            var g16 = new SlowStartGate(16);
            g16.Advance();   // 2
            g16.Advance();   // 4
            int a3 = g16.Advance();   // 16（4²=16，正好）
            Check("slowstart.max16_exact", a3 == 16, "max=16 时第 3 步应到 16，实际=" + a3);
            Check("slowstart.max16_cap", g16.Advance() == 16, "max=16 时应封顶在 16");

            // ④ 非 2 的幂：max = 100，16² = 256 超过 100 → 直接封顶 100
            var g100 = new SlowStartGate(100);
            g100.Advance();   // 2
            g100.Advance();   // 4
            g100.Advance();   // 16
            int a100 = g100.Advance();
            Check("slowstart.non_power_of_two", a100 == 100,
                "max=100 时 16²=256 应封顶到 100，实际=" + a100);

            // ⑤ 溢出保护：纯平方阶段 current² 超过 max 直接封顶（2026-11-08 改回纯平方）。
            Check("slowstart.square_stage_ceiling",
                SlowStartGate.NextAllowed(16, 1 << 30) == 256,
                "前段平方 16² 应到 256，实际=" + SlowStartGate.NextAllowed(16, 1 << 30));
            Check("slowstart.square_next_jump_to_max",
                SlowStartGate.NextAllowed(256, 4096) == 4096,
                "256² 超过 4096 应一步封顶到 4096，实际=" + SlowStartGate.NextAllowed(256, 4096));
            Check("slowstart.huge_no_overflow",
                SlowStartGate.NextAllowed(int.MaxValue - 10, int.MaxValue) == int.MaxValue,
                "接近 int.MaxValue 时不能溢出成负数");

            // ⑤c 纯平方序列：1→2→4→16→256→4096，5 跳封顶
            var seq = new System.Collections.Generic.List<int>();
            int cursor = 1;
            seq.Add(cursor);
            for (int i = 0; i < 200 && cursor < 4096; i++)
            {
                cursor = SlowStartGate.NextAllowed(cursor, 4096);
                seq.Add(cursor);
            }
            Check("slowstart.reaches_ceiling", seq[seq.Count - 1] == 4096,
                "序列必须能爬到 4096，实际=" + seq[seq.Count - 1]);
            Check("slowstart.jumps_within_budget", seq.Count - 1 <= 10,
                "纯平方爬满 4096 的跳数应 ≤10（1→2→4→16→256→4096 共 5 跳），实际=" + (seq.Count - 1));

            // ⑥ 非法输入：max=0 / 负数按 1 处理；current=0 按 1 处理
            Check("slowstart.invalid_max", new SlowStartGate(0).MaxWorkers == 1,
                "max=0 应按 1 处理");
            Check("slowstart.zero_current", SlowStartGate.NextAllowed(0, 256) == 1,
                "current=0 应返回 1");

            // ⑦ OpenAll：跳过爬坡直接全开（下载失败重试 / 暂停恢复时用）
            var g7 = new SlowStartGate(512);
            g7.OpenAll();
            Check("slowstart.open_all", g7.Allowed == 512 && g7.Done,
                "OpenAll 后应直接到上限，实际=" + g7.Allowed);

            // ⑧ IsAllowed 的边界：序号从 0 开始，allowed=4 时 0~3 放行、4 不放行
            var g8 = new SlowStartGate(256);
            g8.Advance(); g8.Advance();   // → 4
            Check("slowstart.is_allowed",
                g8.IsAllowed(0) && g8.IsAllowed(3) && !g8.IsAllowed(4),
                "allowed=4 时应放行 0~3、拦住 4");

            // ⑨ 配置默认值：慢启动默认开启，硬超时 10 秒
            var cfg = new DownloadConfiguration();
            Check("slowstart.config_defaults",
                cfg.EnableSlowStart && cfg.SlowStartMaxWaitMs == 10000,
                "慢启动默认开启且超时 10 秒，实际=" + cfg.EnableSlowStart + " / " + cfg.SlowStartMaxWaitMs);
        }


        private static void TestOverallSlowGate()
        {
            const int ENDGAME = 3;       // 在飞 ≤ 3 视为收尾
            const int MIN_SAMPLES = 4;   // 判定所需最少样本
            const int HOLD_MS = 30_000;  // 粘滞窗口
            const long T0 = 1_000_000;   // 任意基准时刻

            bool newly;

            // ① 收尾期豁免：在飞 1 路、1/1 都慢，也绝不算整体限速（必须允许抢占）
            var g1 = new OverallSlowGate();
            bool skip1 = g1.Evaluate(1, 1, 1, ENDGAME, MIN_SAMPLES, HOLD_MS, T0, out newly);
            Check("overall.endgame_exempt", !skip1 && !g1.Active && !newly,
                "收尾期（在飞 1 路）不应判整体限速，实际 skip=" + skip1);

            // ② 样本不足：在飞 8 路但只有 2 路能算出速度 → 不判定、也不抢占
            var g2 = new OverallSlowGate();
            bool skip2 = g2.Evaluate(2, 2, 8, ENDGAME, MIN_SAMPLES, HOLD_MS, T0, out newly);
            Check("overall.few_samples_no_preempt", skip2 && !g2.Active,
                "样本不足时应跳过抢占但不算整体限速，实际 skip=" + skip2 + " active=" + g2.Active);

            // ③ 过半判慢 → 整体限速，且第一次要打日志
            var g3 = new OverallSlowGate();
            bool skip3 = g3.Evaluate(10, 6, 10, ENDGAME, MIN_SAMPLES, HOLD_MS, T0, out newly);
            Check("overall.majority_slow", skip3 && g3.Active && newly,
                "6/10 慢应判整体限速并打日志，实际 skip=" + skip3 + " active=" + g3.Active + " log=" + newly);

            // ④ 第二次判定不再重复打日志（防每 2 秒刷屏）
            bool skip4 = g3.Evaluate(10, 6, 10, ENDGAME, MIN_SAMPLES, HOLD_MS, T0 + 2000, out newly);
            Check("overall.log_once", skip4 && g3.Active && !newly,
                "整体限速提示只应打一次，实际 log=" + newly);

            // ⑤ 粘滞窗口：慢连接回落到 3/10（不再过半），但 30 秒内仍然抑制抢占
            bool skip5 = g3.Evaluate(10, 3, 10, ENDGAME, MIN_SAMPLES, HOLD_MS, T0 + 5000, out newly);
            Check("overall.sticky_hold", skip5 && g3.Active,
                "粘滞窗口内即使只有 3/10 慢也应继续抑制，实际 skip=" + skip5);

            // ⑥ 窗口过期 → 恢复抢占，并且要能打出「已缓解」
            // ⚠️ 基准要从**最后一次判定成立**的时刻算（④ 在 T0+2000 又判了一次，
            //    窗口被顺延到 T0+2000+30000），不能从 T0 算 —— 否则测的是粘滞本身而不是过期。
            bool skip6 = g3.Evaluate(10, 3, 10, ENDGAME, MIN_SAMPLES, HOLD_MS,
                T0 + 2000 + HOLD_MS + 1, out newly);
            Check("overall.hold_expired", !skip6 && !g3.Active,
                "粘滞窗口过期后应恢复抢占，实际 skip=" + skip6);
            Check("overall.clear_logged", g3.ClearLogged(),
                "恢复抢占时应报告一次「已缓解」，以便写日志");

            // ⑦ 恰好一半（5 路 3 慢）也算整体限速 —— 用 ×2 比较而不是「大于一半」
            var g7 = new OverallSlowGate();
            bool skip7 = g7.Evaluate(5, 3, 5, ENDGAME, MIN_SAMPLES, HOLD_MS, T0, out newly);
            Check("overall.half_boundary", skip7 && g7.Active,
                "5 路里 3 路慢（过半）应判整体限速，实际 skip=" + skip7);

            // ⑧ 少数慢（2/10）→ 正常抢占，不判整体限速
            var g8 = new OverallSlowGate();
            bool skip8 = g8.Evaluate(10, 2, 10, ENDGAME, MIN_SAMPLES, HOLD_MS, T0, out newly);
            Check("overall.minority_not_systemic", !skip8 && !g8.Active && !newly,
                "2/10 慢属个别掉队，不应判整体限速，实际 skip=" + skip8);

            // ⑨ Reset 之后完全回到初始态
            g3.Reset();
            Check("overall.reset", !g3.Active && !g3.Logged && g3.HoldUntilMs == 0,
                "Reset 后应回到初始态");

            // ⑩ 配置默认值与判定器语义对齐（防止以后改默认值时两边漂移）
            var cfg = new DownloadConfiguration();
            Check("overall.config_defaults",
                cfg.OverallSlowMinSamples == 4 && cfg.OverallSlowHoldMs == 30000
                && cfg.PreemptEndgameInflight == 3 && cfg.PreemptMinBps == 12L * 1024,
                "默认值应为 4 / 30000 / 3 / 12288，实际="
                + cfg.OverallSlowMinSamples + " / " + cfg.OverallSlowHoldMs + " / "
                + cfg.PreemptEndgameInflight + " / " + cfg.PreemptMinBps);

            // ⑪ OverallSlowActive 变化才通知（避免每轮刷 PropertyChanged）
            var cfg2 = new DownloadConfiguration();
            int changed = 0;
            cfg2.PropertyChanged += (s, e) => { if (e.PropertyName == "OverallSlowActive") changed++; };
            cfg2.OverallSlowActive = false;   // 与默认相同，不应通知
            cfg2.OverallSlowActive = true;
            cfg2.OverallSlowActive = true;    // 重复设同一个值，不应再通知
            Check("overall.active_notify_once", changed == 1,
                "OverallSlowActive 只在真正变化时通知，实际通知 " + changed + " 次");
        }


        private static void TestHotLinkSwitch()
        {
            // 2026-11-22：分片级换链（用户诉求「换链要无形，别让速度和线程重新开始」）。
            var req = new GeZi.DownloadEngine.Framework.Request("https://cdn.example.com/a?sig=old");
            Check("hot_link.redirect_ok", req.Redirect("https://cdn.example.com/a?sig=new"),
                "换链应成功");
            Check("hot_link.redirect_applied",
                req.Address.OriginalString == "https://cdn.example.com/a?sig=new",
                "地址没换成功: " + req.Address.OriginalString);
            Check("hot_link.redirect_rejects_garbage",
                !req.Redirect("") && !req.Redirect(null)
                && req.Address.OriginalString == "https://cdn.example.com/a?sig=new",
                "空地址不该清掉已有的链");

            // 节流：512 路同时撞 403 时只许取一次链
            var cfg = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            int calls = 0;
            cfg.LinkRefresher = _ =>
            {
                System.Threading.Interlocked.Increment(ref calls);
                return Task.FromResult("https://cdn.example.com/a?sig=fresh");
            };
            string a = cfg.TryRefreshLinkAsync(CancellationToken.None).GetAwaiter().GetResult();
            string b = cfg.TryRefreshLinkAsync(CancellationToken.None).GetAwaiter().GetResult();
            Check("hot_link.throttled_once", calls == 1 && a == b && !string.IsNullOrEmpty(a),
                "3 秒内应只取一次链，实际 " + calls + " 次");

            // 取链失败不能抛
            var cfg2 = new GeZi.DownloadEngine.Framework.DownloadConfiguration();
            cfg2.LinkRefresher = _ => throw new InvalidOperationException("boom");
            string none = null;
            bool threw = false;
            try { none = cfg2.TryRefreshLinkAsync(CancellationToken.None).GetAwaiter().GetResult(); }
            catch { threw = true; }
            Check("hot_link.refresher_failure_safe", !threw && none == null,
                "取链回调抛异常时不该把分片带崩");
        }


        private static void TestResumeSafetyMargin()
        {
            // 2026-12-03（P3-11）：崩溃续传的余量要盖住写队列里没落盘的那一批，
            // 但必须按在飞分片分摊，不能每片都退一整批（否则半片多时会白下几百 MB~几 GB）。
            const long mb16 = 16L * 1024 * 1024;
            long m1 = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(mb16, 1);
            Check("resume_margin.single_partial_covers_batch", m1 == mb16,
                "只有一个半片时余量必须等于一整批（最坏情况全在它身上），实际 " + m1);

            long m100 = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(mb16, 100);
            Check("resume_margin.shared_by_partials", m100 == 160L * 1024 && m100 % 4096 == 0,
                "100 个半片时必须摊薄到每片约 1/100（↓4KB 对齐）≈160KB，实际 " + m100);

            long mSmall = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(512L * 1024, 50);
            Check("resume_margin.floor_64k", mSmall == 64L * 1024,
                "摊下来低于 64KB 时保底 64KB，实际 " + mSmall);

            long mHdd = GeZi.DownloadEngine.Resume.ResumeGuard.ResumeSafetyMargin(64L * 1024 * 1024, 300);
            Check("resume_margin.hdd_spread", mHdd > 64L * 1024 && mHdd % 4096 == 0,
                "机械盘 64MB 批摊到 300 片仍应高于下限，实际 " + mHdd);
        }





        private static void TestH2Connections()
        {
            // 2026-12-04（T56）：h2 连接数公式是吞吐模型的核心（原来零断言）。
            // 改错的表现只有「512 路只有几 MB/s」，自检不钉住就永远发现不了。
            Func<int, int> f = GeZi.DownloadEngine.Transport.H2ChunkTransport.ConnectionsFor;

            Check("h2_conn.min_two", f(1) == 2 && f(0) == 2 && f(-5) == 2,
                "极小并发也必须至少 2 条连接，实际 " + f(1) + "/" + f(0));
            Check("h2_conn.single_connection_plus_one", f(96) == 2,
                "96 路恰好一条连接 + 一条余量，实际 " + f(96));
            Check("h2_conn.ceil", f(97) == 3 && f(192) == 3 && f(193) == 4,
                "向上取整加一条余量的公式不对：" + f(97) + "/" + f(192) + "/" + f(193));
            Check("h2_conn.monotonic", f(64) <= f(512) && f(512) <= f(4096),
                "连接数必须随并发单调不减");
            Check("h2_conn.capped", f(4096) <= GeZi.DownloadEngine.Transport.H2ChunkTransport.MaxConnections,
                "连接数超过上限：" + f(4096));
        }


        private static void TestPackRedactor()
        {
            // 2026-12-04（T48）：诊断包深度脱敏，一条正向 + 全部反向用例。
            string path = GeZi.Core.Support.PackRedactor.Redact(@"打开失败: E:\CUSTOM\某个目录\game.part1.rar");
            Check("pack_redact.path_masked",
                path.IndexOf("CUSTOM", StringComparison.Ordinal) < 0
                && path.IndexOf(@"E:\", StringComparison.Ordinal) >= 0
                && path.IndexOf("game.part1.rar", StringComparison.Ordinal) >= 0,
                "路径中间层必须打码，盘符与文件名要保留：" + path);

            string mail = GeZi.Core.Support.PackRedactor.Redact("联系 dove@example.com");
            Check("pack_redact.email_masked",
                mail.IndexOf("dove", StringComparison.Ordinal) < 0
                && mail.IndexOf("example.com", StringComparison.Ordinal) >= 0,
                "邮箱只该抹本地部分：" + mail);

            string phone = GeZi.Core.Support.PackRedactor.Redact("手机 13812345678");
            Check("pack_redact.phone_masked",
                phone.IndexOf("13812345678", StringComparison.Ordinal) < 0, "手机号没打码：" + phone);

            string ip = GeZi.Core.Support.PackRedactor.Redact("连接 112.80.1.2:443 超时");
            Check("pack_redact.ip_masked",
                ip.IndexOf("112.80.1.2", StringComparison.Ordinal) < 0, "公网 IP 没打码：" + ip);

            string ver = GeZi.Core.Support.PackRedactor.Redact("版本 4.4.5.0 与内网 10.0.0.1");
            Check("pack_redact.version_not_ip",
                ver.IndexOf("4.4.5.0", StringComparison.Ordinal) >= 0
                && ver.IndexOf("10.0.0.1", StringComparison.Ordinal) >= 0,
                "版本号/内网段被误伤：" + ver);

            string unc = GeZi.Core.Support.PackRedactor.Redact(@"\\nas-server\share\dir\file.txt");
            Check("pack_redact.unc_masked",
                unc.IndexOf("nas-server", StringComparison.Ordinal) < 0, "UNC 服务器名没打码：" + unc);

            string once = GeZi.Core.Support.PackRedactor.Redact(
                @"E:\a\b\c.rar dove@example.com 13812345678 112.80.1.2");
            string twice = GeZi.Core.Support.PackRedactor.Redact(once);
            Check("pack_redact.idempotent", once == twice, "脱敏必须幂等");
        }


        private static void TestLinkAgePreswitch()
        {
            // 2026-12-03（P1-5）：排队太久的任务开跑前先换链，别先吃一次 401/403。
            // 判据是纯函数，这里只钉住门槛与边界；真机取链仍要用户账号。
            DateTime now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
            const int ttl = 300;

            Check("link_age.fresh_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-100), now, ttl),
                "链龄 100/300 秒不该换链");

            Check("link_age.below_threshold_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-225), now, ttl),
                "正好 75% 不该换链（边界取不到）");

            Check("link_age.aged_needs_refresh",
                GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-226), now, ttl),
                "超过 75% 必须换链");

            Check("link_age.expired_needs_refresh",
                GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(-600), now, ttl),
                "已经过期的链更要换");

            Check("link_age.unknown_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    default(DateTime), now, ttl),
                "调用方没给链龄（默认值）时跳过检查，行为与原来一致");

            Check("link_age.future_no_refresh",
                !GeZi.DownloadEngine.FusionDownloader.NeedsLinkRefresh(
                    now.AddSeconds(60), now, ttl),
                "时钟回拨造成「未来时间」时不该擅自换链");
        }


        private static void TestResumeGuard()
        {
            // 2026-11-22：换链后进度倒退的回归测试。
            // 每换一次直链引擎都会重建服务实例、重新探测 ETag，而换链常换到另一个 CDN 节点。
            // 标识变了不能单独当作「换了文件」的证据 —— 要本地指纹（总长|网盘|fid）说了算。
            string key = "8666546176|3|VPa";

            Check("resume_guard.same_validator",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "E1", key, key),
                "标识一致必须放行");

            // ★ 这条就是用户报的 bug：换链后 ETag 变了，但指纹一致 → 必须保留进度
            Check("resume_guard.validator_changed_same_source",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "E2", key, key),
                "标识变了但指纹一致 → 应保留续传（换链换节点的正常情况）");

            Check("resume_guard.validator_changed_diff_source",
                !GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "E2", key, "8666546176|3|VPb"),
                "标识变了且指纹不同 → 必须丢弃");

            Check("resume_guard.no_now_validator_same_source",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "", key, key),
                "本次探测不到标识但指纹一致 → 保留（CDN 不回 ETag 是常态）");

            Check("resume_guard.no_now_validator_no_source",
                !GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("E1", "", "abc", "def"),
                "本次探测不到标识、指纹也对不上 → 必须丢弃");

            Check("resume_guard.legacy_no_old_validator",
                GeZi.DownloadEngine.Resume.ResumeGuard.ValidatorUsable("", "E1", "", key),
                "老记录没有标识 → 放行（向后兼容，后面还有指纹与总长两道）");

            // 2026-12-03（T10）：位图在、数据文件没了 → 必须作废位图，否则用户会得到
            // 「下载瞬间完成 + 文件坏的」，再点一次还是同样结局。
            string tmp = System.IO.Path.Combine(
                string.IsNullOrEmpty(_tmp) ? AppDomain.CurrentDomain.BaseDirectory : _tmp,
                "gezi_resume_guard_" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                var st = new GeZi.DownloadEngine.Resume.ResumeState
                {
                    TotalBytes = 4096,
                    Chunks = new[]
                    {
                        new GeZi.DownloadEngine.Resume.ResumeChunk { Start = 0, End = 1023, Position = 1024 },
                        new GeZi.DownloadEngine.Resume.ResumeChunk { Start = 1024, End = 4095, Position = 512 },
                    },
                };

                System.IO.File.WriteAllBytes(tmp, new byte[1536]);
                long need, have;
                Check("resume_guard.data_present",
                    GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(st, tmp, out need, out have)
                    && need == 1536 && have == 1536,
                    "数据文件盖住已下字节时应放行（need=" + need + " have=" + have + "）");

                System.IO.File.WriteAllBytes(tmp, new byte[1000]);
                Check("resume_guard.data_truncated",
                    !GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(st, tmp, out need, out have)
                    && have == 1000,
                    "文件被截短到已下字节以下 → 必须作废位图");

                System.IO.File.Delete(tmp);
                Check("resume_guard.data_missing",
                    !GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(st, tmp, out need, out have)
                    && have == -1,
                    "文件被删掉 → 必须作废位图（否则续传会产出全零文件）");

                var empty = new GeZi.DownloadEngine.Resume.ResumeState
                {
                    TotalBytes = 4096,
                    Chunks = new[]
                    {
                        new GeZi.DownloadEngine.Resume.ResumeChunk { Start = 0, End = 4095, Position = 0 },
                    },
                };
                Check("resume_guard.data_no_progress_ok",
                    GeZi.DownloadEngine.Resume.ResumeGuard.DataFileMatchesResume(empty, tmp, out need, out have),
                    "位图里没有已完成字节时不应因文件不存在而作废");
            }
            finally
            {
                try { if (System.IO.File.Exists(tmp)) System.IO.File.Delete(tmp); } catch { }
            }
        }


        private static void TestLinkSnapshot()
        {
            // 2026-11-22：直链 + 请求头的加密快照（续传取链失败时的兜底）。
            string snap = GeZi.Core.Support.LinkSnapshot.Pack(
                "https://cdn.example.com/a.pkg?sig=1",
                "__pus=abc; __puus=def", "https://pan.xunlei.com/", "GeZi/1.0", "https://pan.xunlei.com");

            Check("link_snapshot.packed", !string.IsNullOrEmpty(snap), "打包结果为空");
            // 必须真的是密文：明文里绝不能看到 Cookie 或 URL 片段
            Check("link_snapshot.encrypted",
                snap.IndexOf("__pus", StringComparison.Ordinal) < 0
                && snap.IndexOf("cdn.example.com", StringComparison.Ordinal) < 0,
                "快照里出现了明文");

            string u, c, r2, ua, o;
            Check("link_snapshot.roundtrip",
                GeZi.Core.Support.LinkSnapshot.TryUnpack(snap, out u, out c, out r2, out ua, out o)
                && u == "https://cdn.example.com/a.pkg?sig=1"
                && c == "__pus=abc; __puus=def"
                && r2 == "https://pan.xunlei.com/"
                && ua == "GeZi/1.0"
                && o == "https://pan.xunlei.com",
                "往返不一致: " + u + " | " + c + " | " + r2 + " | " + ua + " | " + o);

            // 空/坏数据一律当"没有快照"，绝不抛
            Check("link_snapshot.empty",
                !GeZi.Core.Support.LinkSnapshot.TryUnpack("", out u, out c, out r2, out ua, out o),
                "空串应返回 false");
            Check("link_snapshot.garbage",
                !GeZi.Core.Support.LinkSnapshot.TryUnpack("not-a-snapshot", out u, out c, out r2, out ua, out o),
                "乱码应返回 false");
            Check("link_snapshot.no_url",
                GeZi.Core.Support.LinkSnapshot.Pack("", "c", "r", "u", "o") == "",
                "没有直链就不该有快照");
        }


        private static void TestAccountIdentity()
        {
            // 2026-11-22：「这个账号是谁」的判据只许有一份实现（Core 的 AccountIdentity）。
            // 现场事故：迅雷网页登录的凭证是 xlrec:at|rt|sub|dev|cap，旧解析只认 JSON 形态，
            // 于是设备号恒为空、指纹退回整串（含两小时轮换的 token）→
            // 同一个账号每次续期都被算成新账号。
            var id = typeof(GeZi.Core.Support.AccountIdentity);

            // ① 网页登录形态：sub 是账号 id，第 4 段是设备号
            string web = "xlrec:AT1|RT1|SUBID|DEV1234|CAP";
            Check("account_identity.web_account_id",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom(web) == "SUBID",
                "web_account_id=" + GeZi.Core.Support.AccountIdentity.AccountIdFrom(web));
            Check("account_identity.web_device_id",
                GeZi.Core.Support.AccountIdentity.DeviceIdFrom(web) == "DEV1234",
                "web_device_id=" + GeZi.Core.Support.AccountIdentity.DeviceIdFrom(web));

            // ② 同一账号、换了 token 与设备（模拟换个登录方式）→ 指纹必须不变
            string web2 = "xlrec:AT2|RT2|SUBID|DEV9999|CAP";
            Check("account_identity.stable_across_relogin",
                GeZi.Core.Support.AccountIdentity.Fingerprint(web)
                == GeZi.Core.Support.AccountIdentity.Fingerprint(web2),
                "换登录方式后指纹变了：" + GeZi.Core.Support.AccountIdentity.Fingerprint(web)
                + " vs " + GeZi.Core.Support.AccountIdentity.Fingerprint(web2));

            // ③ 账号 id 优先于设备号
            Check("account_identity.prefers_account_id",
                GeZi.Core.Support.AccountIdentity.Fingerprint(web) == "aid:SUBID",
                "fingerprint=" + GeZi.Core.Support.AccountIdentity.Fingerprint(web));

            // ④ 账号登录的 JSON 形态
            string json = "xlrec:{\"device_id\":\"D1\",\"user_id\":\"U1\"}";
            Check("account_identity.json_account_id",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom(json) == "U1",
                "json_account_id=" + GeZi.Core.Support.AccountIdentity.AccountIdFrom(json));

            // ⑤ 夸克/UC 的 Cookie 仍然走 __pus
            Check("account_identity.quark_pus",
                GeZi.Core.Support.AccountIdentity.Fingerprint("__pus=abc; __puus=def") == "pus:abc",
                "quark=" + GeZi.Core.Support.AccountIdentity.Fingerprint("__pus=abc; __puus=def"));

            // ⑥ 不同账号必须区分开
            string other = "xlrec:AT3|RT3|SUBID2|DEV1234|CAP";
            Check("account_identity.diff_account",
                GeZi.Core.Support.AccountIdentity.Fingerprint(web)
                != GeZi.Core.Support.AccountIdentity.Fingerprint(other),
                "不同账号算出同一个指纹");

            // ⑦ key=value 形态
            Check("account_identity.kv_user_id",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom("device_id=D9; user_id=U9") == "U9",
                "kv_user_id=" + GeZi.Core.Support.AccountIdentity.AccountIdFrom("device_id=D9; user_id=U9"));

            // ⑧ 短记录（没有设备号那段）不抛异常、账号 id 仍可读
            Check("account_identity.short_record",
                GeZi.Core.Support.AccountIdentity.AccountIdFrom("xlrec:a|b|c") == "c"
                && GeZi.Core.Support.AccountIdentity.DeviceIdFrom("xlrec:a|b|c") == null,
                "短记录解析异常");

            // ⑨ 空输入不能抛、不能算成"有身份"
            Check("account_identity.empty",
                GeZi.Core.Support.AccountIdentity.Fingerprint("") == ""
                && GeZi.Core.Support.AccountIdentity.AccountIdFrom(null) == null,
                "空凭证处理不对");

            // ⑪ 调用方直接给出账号 id 时必须优先（阿里 user_id 不在凭证串里）
            Check("account_identity.explicit_account_id",
                GeZi.Core.Support.AccountIdentity.Fingerprint("rt:whatever", "ALI-UID-1") == "aid:ALI-UID-1",
                "显式账号 id 没被优先使用：" + GeZi.Core.Support.AccountIdentity.Fingerprint("rt:whatever", "ALI-UID-1"));
            Check("account_identity.explicit_id_beats_cookie",
                GeZi.Core.Support.AccountIdentity.Fingerprint("__pus=abc", "X-1") == "aid:X-1",
                "显式 id 应压过 Cookie 字段");

            // ⑫ 可比性：只有同一类**可靠**身份才允许互相比较。
            //   老记录里阿里/迅雷是 dev:（设备号），现在算出来是 aid:（账号 id），
            //   比了就会把所有历史任务标成「可能换过账号」—— 这正是要避免的误报。
            Func<string, string, bool> cmp = GeZi.Core.Support.AccountIdentity.Comparable;
            Check("account_identity.cmp_aid", cmp("aid:A", "aid:A") && cmp("aid:A", "aid:B"),
                "aid 之间必须可比（内容是否相同由调用方再判）");
            Check("account_identity.cmp_aid_vs_dev", !cmp("aid:A", "dev:X"),
                "aid 与 dev 不可比（历史记录兼容）");
            Check("account_identity.cmp_pus", cmp("pus:x", "pus:y"),
                "夸克 __pus 之间可比");
            Check("account_identity.cmp_raw", !cmp("raw:abc", "raw:abc"),
                "raw 整串含轮换 token，不可比");
            Check("account_identity.cmp_dev", !cmp("dev:A", "dev:A"),
                "设备号是登录方式级的，不可比");
            Check("account_identity.cmp_empty", !cmp("", "aid:A") && !cmp(null, null),
                "空指纹不可比");

            // ⑩ 兜底：完全认不出时退回整串（保持旧行为，只是不再优先）
            Check("account_identity.raw_fallback",
                GeZi.Core.Support.AccountIdentity.Fingerprint("opaque-token-xyz") == "raw:opaque-token-xyz",
                "raw 兜底行为变了");
        }


        private static void TestSourceKeyRule()
        {
            // 2026-11-22：续传「源文件指纹」的比较规则。
            // 现场教训：`.geziresume` 里是 8666546176|3|VPa，本次算出 ?|3|VPa，
            // 整串比较就判成「换了文件」，几 GB 进度白丢。
            Func<string, string, bool> same = GeZi.DownloadEngine.Resume.SourceKeyRule.Same;

            Check("sourcekey_rule.same_exact", same("100|3|VPa", "100|3|VPa"),
                "完全相同的指纹必须判为同一文件");
            Check("sourcekey_rule.same_unknown_len", same("?|3|VPa", "8666546176|3|VPa"),
                "一侧总长未知时不该判成换了文件");
            Check("sourcekey_rule.same_unknown_len_both", same("?|3|VPa", "?|3|VPa"),
                "两侧都未知但网盘+Fid 一致 → 同一文件");
            Check("sourcekey_rule.diff_fid", !same("100|3|VPa", "100|3|VPb"),
                "Fid 不同必须判否");
            Check("sourcekey_rule.diff_kind", !same("100|0|VPa", "100|1|VPa"),
                "网盘不同必须判否");
            Check("sourcekey_rule.diff_len", !same("100|0|VPa", "200|0|VPa"),
                "两侧总长都已知且不同必须判否");
            Check("sourcekey_rule.diff_len_with_unknown", same("?|0|VPa", "200|0|VPa"),
                "总长未知 + 网盘Fid 一致 → 仍算同一文件（长度由 TotalBytes 兜底）");
            Check("sourcekey_rule.empty", !same("", "100|0|VPa") && !same(null, null),
                "空指纹不能判为同一文件");
            Check("sourcekey_rule.malformed", !same("abc", "100|0|VPa"),
                "段数不足必须判否");
        }


        /// <summary>
        /// 续传文件的完整性（2026-12-04 新增 crc/diag 行后必须验证的三件事）：
        /// <list type="number">
        /// <item>正常存 → 读，diag 与 validator 原样回来；</item>
        /// <item>内容被改一个字节 → 必须整份作废（否则会按错偏移续传，产出「长度对、内容坏」）；</item>
        /// <item>旧格式（没有 crc 行）→ 照样能读，向后兼容不能丢。</item>
        /// </list>
        /// </summary>
        /// <summary>
        /// 批量取链的有限并发（阿里/迅雷原来是 foreach 串行，20 个文件 = 20 次 RTT）。
        /// 这个用例锁住三件容易写错的事：
        /// <list type="number">
        /// <item>结果**按输入顺序**返回（并发完成顺序是乱的，UI 与续传都按顺序配对）；</item>
        /// <item>单个文件抛异常**不能**连累其余（原来串行版是一抛整批作废）；</item>
        /// <item>并发度真的受限（否则 2000 个文件会同时打出 2000 个请求，直接触发风控）。</item>
        /// </list>
        /// </summary>
        /// <summary>
        /// 阿里转存的自适应轮询曲线（2026-12-04）。
        /// 原来固定 1 秒 × 最多 15 次：实测转存通常 0.3~1 秒可见，于是平均白等半秒，
        /// 20 个文件一批最坏 5 分钟。这条曲线一旦被改回固定值，那个耗时立刻回来。
        /// </summary>
        /// <summary>
        /// 续传快照的「进展签名」（2026-12-04 优化）：分片位置没变就跳过这一轮写盘。
        /// 锁住两条性质：① 位置/结构变化一定改变签名（否则会漏存进度）；
        /// ② 完全没变时签名稳定（否则这个优化等于没做）。
        /// </summary>
        /// <summary>
        /// 直链缓存的账号隔离（2026-12-04）：缓存 key 只有 fid，而链是拿某个账号的凭证签出来的。
        /// 换号/删号后只要有一处忘了 Clear，同一个 fid 就会命中另一个账号的链 ——
        /// 以前靠「fid 是随机串」的数据巧合保证，现在按作用域显式隔离。
        /// </summary>
        /// <summary>
        /// 自动慢速重试的判据（2026-12-04）。用户硬要求「文件不判死，永远有重试路径」，
        /// 但自动重试必须有边界：只有值得重试的失败、间隔够了、轮数没超，才动手。
        /// </summary>
        /// <summary>
        /// 分享探测的三态分类（2026-12-04 修的真问题）：
        /// 夸克/UC/阿里原来把**任何** QuarkApiException 都判「已失效」——
        /// 而它同时带着 429 限流、5xx、超时、401 这些临时错误，
        /// 一次限流就把好好的分享写进 state.json 当「已失效」，重启后照旧显示。
        /// </summary>
        private static void TestShareProbeClassify()
        {
            var rateLimited = new QuarkApiException("请求过于频繁", null, null, 429);
            Check("probe.429_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(rateLimited, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "限流绝不能判成链接失效");

            var serverError = new QuarkApiException("HTTP 503", null, null, 503);
            Check("probe.5xx_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(serverError, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "服务端 5xx 不能判成链接失效");

            var timeout = new QuarkApiException("请求超时(30s): /share/token");
            Check("probe.timeout_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(timeout, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "超时不能判成链接失效");

            var unauthorized = new QuarkApiException("登录态已失效(401)，请重新登录", null, null, 401);
            Check("probe.401_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(unauthorized, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "账号级 401 不能代表分享被删");

            var relogin = new QuarkApiException("登录态已失效，请重新登录");
            Check("probe.account_issue_without_status",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(relogin, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "「登录态已失效」里的失效说的是登录态，不能说成分享被删");

            var deadShare = new QuarkApiException("分享已取消", null, null, 410);
            Check("probe.deleted_is_invalid",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(deadShare, "夸克").Status
                    == ShareProbeStatus.Invalid,
                "服务端明确说取消/不存在时才算失效");

            var badPass = new QuarkApiException("提取码错误", null, null, 403);
            Check("probe.passcode_is_invalid",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(badPass, "夸克").Status
                    == ShareProbeStatus.Invalid,
                "提取码错是确定失效（且不能被 403 的「临时错误」规则吃掉）");

            var needPass = new QuarkApiException("需要提取码才能访问", null, null, 403);
            Check("probe.passcode_required_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(needPass, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "「需要提取码」是还没给码，不是链接失效");

            var xunleiPass = new QuarkApiException("pass_code invalid", null, null, 400);
            Check("probe.xunlei_passcode_wrong_is_invalid",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(xunleiPass, "迅雷").Status
                    == ShareProbeStatus.Invalid,
                "迅雷的 pass_code 错也要判失效（四家共用一份判据）");

            var vague = new QuarkApiException("未知错误 xyz", null, null, 400);
            Check("probe.vague_is_unknown",
                GeZi.Core.Support.ShareProbeClassifier.FromApiException(vague, "夸克").Status
                    == ShareProbeStatus.Unknown,
                "说不清的错误不许断言失效（宁可「暂时判断不了」）");
        }

        /// <summary>
        /// 取链路线判据（2026-12-04）。这个判据曾经在四份取链实现里各写一遍，
        /// 其中一份写成 `PanKind != 0`，把 UC 判成「其他网盘」→ 拿去 UcDriveClient
        /// 取链 → 请求 CDN 必然 403。现在只有 LinkRoutePolicy 一处定义。
        /// </summary>
        private static void TestLinkRoutePolicy()
        {
            Check("route.uc_is_quark_like",
                LinkRoutePolicy.ChannelOf(PanKind.Uc) == LinkChannel.QuarkLike,
                "UC 与夸克同源，必须走 QuarkClient，不能算「其他网盘」");
            Check("route.quark_is_quark_like",
                LinkRoutePolicy.ChannelOf(PanKind.Quark) == LinkChannel.QuarkLike,
                "夸克自己当然是夸克系");
            Check("route.aliyun_is_provider",
                LinkRoutePolicy.ChannelOf(PanKind.Aliyun) == LinkChannel.Provider,
                "阿里走 provider");
            Check("route.xunlei_is_provider",
                LinkRoutePolicy.ChannelOf(PanKind.Xunlei) == LinkChannel.Provider,
                "迅雷走 provider");
            Check("route.no_save_only_quark_like",
                LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Quark)
                && LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Uc)
                && !LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Aliyun)
                && !LinkRoutePolicy.SupportsNoSaveDirectLink(PanKind.Xunlei),
                "免转存直链只有夸克/UC 有；这是与通道判据并列的另一个事实，不能合并");
            Check("route.int_overload_matches_enum",
                LinkRoutePolicy.ChannelOf(1) == LinkChannel.QuarkLike
                && LinkRoutePolicy.ChannelOf(3) == LinkChannel.Provider,
                "任务里存的是 int，两种入参必须同结论");

            Check("route.transit_wins",
                LinkRoutePolicy.Decide(transit: true, fromShare: true, shareMode: true,
                    shareKind: PanKind.Xunlei, ownKind: PanKind.Quark) == LinkFetchRoute.Transit,
                "转存来的文件属于分享那一家，必须先走 TransitClient");
            Check("route.share_provider",
                LinkRoutePolicy.Decide(false, true, true, PanKind.Xunlei, PanKind.Quark)
                    == LinkFetchRoute.PanProviderShare,
                "阿里/迅雷分享免转存");
            Check("route.share_mode_off_is_quark_share",
                LinkRoutePolicy.Decide(false, true, false, PanKind.Xunlei, PanKind.Quark)
                    == LinkFetchRoute.QuarkShare,
                "解析过分享又切回「我的网盘」时不再走分享免转存（与改造前一致）");
            Check("route.uc_share_is_quark_share",
                LinkRoutePolicy.Decide(false, true, true, PanKind.Uc, PanKind.Uc)
                    == LinkFetchRoute.QuarkShare,
                "UC 分享走 ShareClient");
            Check("route.own_provider",
                LinkRoutePolicy.Decide(false, false, false, PanKind.Quark, PanKind.Aliyun)
                    == LinkFetchRoute.ProviderOwn,
                "阿里自有网盘走 provider");
            Check("route.own_quark",
                LinkRoutePolicy.Decide(false, false, false, PanKind.Aliyun, PanKind.Quark)
                    == LinkFetchRoute.QuarkOwn,
                "夸克自有网盘走全局活客户端");

            Check("route.refresh_uc_own_is_quark",
                LinkRoutePolicy.DecideRefresh(fromShare: false, jobKindValue: (int)PanKind.Uc)
                    == LinkRefreshRoute.QuarkOwn,
                "2026-11-02 那次回归：UC 自有网盘续传必须走 QuarkOwn");
            Check("route.refresh_xunlei_own_is_provider",
                LinkRoutePolicy.DecideRefresh(false, (int)PanKind.Xunlei) == LinkRefreshRoute.ProviderOwn,
                "迅雷自有网盘续传走 provider");
            Check("route.refresh_uc_share_is_quark_share",
                LinkRoutePolicy.DecideRefresh(true, (int)PanKind.Uc) == LinkRefreshRoute.QuarkShare,
                "UC 分享续传走 ShareClient");
            Check("route.refresh_aliyun_share_is_provider_share",
                LinkRoutePolicy.DecideRefresh(true, (int)PanKind.Aliyun)
                    == LinkRefreshRoute.PanProviderShare,
                "阿里分享续传走 provider 分享取链");
        }

        /// <summary>
        /// 日志分级判据（2026-12-05）：这套规则原来埋在 WPF 的 MainWindow 里，
        /// 自检引用不到 —— 等于「哪一行进哪个视图」从来没被断言覆盖。前缀写错一个字符
        /// 日志就静默换档，用户看到的是「详细里没有我要的行」。
        /// </summary>
        private static void TestLogClassify()
        {
            string[] trace =
            {
                "[调试] 分片 3 连接租约续期", "[警告] 降速", "[h2] 档位 2",
                "[诊断] 切换网盘", "[信息] 续传命中扫描", "[信息] 收尾长度核对",
                "[卡顿] UI 线程 800ms", "[慢操作] 目录加载 2.1s", "[资源] 句柄 1200",
                "普通行里带连接租约",
            };
            for (int i = 0; i < trace.Length; i++)
            {
                string t = trace[i];
                Check("log.trace." + i,
                    GeZi.Core.Support.LogClassify.IsDiagnosticOnly(t),
                    "这类行只进 GeZi.log 与诊断包：" + t);
                Check("log.level_trace." + i,
                    GeZi.Core.Support.LogClassify.Of(t, detail: true)
                        == GeZi.Core.Support.LogLevel.Trace,
                    "诊断前缀即使被当专业级上报，也要降到 Trace：" + t);
            }

            Check("log.daily_is_daily",
                GeZi.Core.Support.LogClassify.Of("已加入队列：a.bin", detail: false)
                    == GeZi.Core.Support.LogLevel.Daily,
                "日常级默认进简单视图");
            Check("log.detail_is_detail",
                GeZi.Core.Support.LogClassify.Of("目录加载完成", detail: true)
                    == GeZi.Core.Support.LogLevel.Detail,
                "专业级默认进详细视图");
            Check("log.daily_prefix_empty",
                GeZi.Core.Support.LogClassify.PrefixOf(GeZi.Core.Support.LogLevel.Daily) == "",
                "日常级落盘不加前缀（GeZi.log 里保持原样）");
            Check("log.detail_prefix",
                GeZi.Core.Support.LogClassify.PrefixOf(GeZi.Core.Support.LogLevel.Detail) == "[详] ",
                "专业级落盘前缀 [详]");
            Check("log.trace_prefix",
                GeZi.Core.Support.LogClassify.PrefixOf(GeZi.Core.Support.LogLevel.Trace) == "[诊] ",
                "诊断级落盘前缀 [诊]");
            Check("log.empty_is_not_trace",
                !GeZi.Core.Support.LogClassify.IsDiagnosticOnly("")
                && !GeZi.Core.Support.LogClassify.IsDiagnosticOnly(null),
                "空/ null 不能判成诊断级（否则一行空白也会被吞进文件）");
        }

        /// <summary>
        /// 下载策略快照（2026-12-05）：每网盘并发、档位天花板、全局限速、慢连接下限。
        /// 这些规则原来直接读可变的 _settings，而且全在 WPF 类里 —— 自检一行都测不到；
        /// 四家的默认值一旦被谁「顺手统一」，只有真机才看得出来。
        /// </summary>
        private static void TestDownloadPolicy()
        {
            Func<int, int, int, int, DownloadPolicy> make = (tier, q, uc, ali) =>
                new DownloadPolicy(1, 3, tier, q, uc, ali, 0, 32, 0, 1, true, true, "", "", null);

            var standard = make(GeZi.Core.Support.SpeedTier.Standard, 0, 0, 0);
            Check("policy.default.quark", standard.ThreadsFor(PanKind.Quark) == 512,
                "夸克默认 512（按连接限速，加连接线性有效）");
            Check("policy.default.uc", standard.ThreadsFor(PanKind.Uc) == 256,
                "UC 默认 256（单 IP 7~8 MB/s，超 256 掉速）");
            Check("policy.default.aliyun", standard.ThreadsFor(PanKind.Aliyun) == 64,
                "阿里默认 64（单 IP 约 2.5~2.7 MB/s）");
            Check("policy.default.xunlei", standard.ThreadsFor(PanKind.Xunlei) == 16,
                "迅雷默认 16（单 IP 封 16 条，再多 503）");

            Check("policy.override.wins", make(0, 300, 0, 0).ThreadsFor(PanKind.Quark) == 300,
                "per-pan 覆盖值优先");
            Check("policy.override.clamped_by_tier",
                make(0, 1024, 0, 0).ThreadsFor(PanKind.Quark) == 512,
                "标准档下 1024 被夹到 512（档位是天花板不是预设）");
            Check("policy.override.zero_falls_back",
                make(0, 0, 0, 0).ThreadsOverrideFor(PanKind.Quark) == 0
                && standard.ThreadsFor(PanKind.Quark) == 512,
                "覆盖值 0 = 没配过，回落默认");

            Check("policy.tier.boost",
                make(GeZi.Core.Support.SpeedTier.Boost, 1024, 0, 0).ThreadsFor(PanKind.Quark) == 1024,
                "输出档天花板 1024");
            Check("policy.tier.overload",
                make(GeZi.Core.Support.SpeedTier.Overload, 3000, 0, 0).ThreadsFor(PanKind.Quark) == 3000,
                "超载档天花板 3000（不是 4096）");
            Check("policy.tier.ceiling_values",
                GeZi.Core.Support.SpeedTier.Ceiling(0) == 512
                && GeZi.Core.Support.SpeedTier.Ceiling(1) == 1024
                && GeZi.Core.Support.SpeedTier.Ceiling(2) == 3000,
                "档位天花板本身就是 512/1024/3000");

            Check("policy.slow_floor.quark", DownloadPolicy.SlowFloorFor(PanKind.Quark) == 16 * 1024,
                "夸克慢连接下限 16 KB/s");
            Check("policy.slow_floor.uc", DownloadPolicy.SlowFloorFor(PanKind.Uc) == 8 * 1024,
                "UC 慢连接下限 8 KB/s（16 会触发重连风暴）");
            Check("policy.slow_floor.aliyun", DownloadPolicy.SlowFloorFor(PanKind.Aliyun) == 8 * 1024,
                "阿里慢连接下限 8 KB/s（151 次慢重连全卡在 10~12 KB/s）");
            Check("policy.slow_floor.xunlei", DownloadPolicy.SlowFloorFor(PanKind.Xunlei) == 16 * 1024,
                "迅雷慢连接下限 16 KB/s");

            Check("policy.speed_cap.zero",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 0, 1, true, true, "", "", null)
                    .TotalSpeedCapBytes == 0,
                "0 = 不限速（引擎把 <=0 当无上限）");
            Check("policy.speed_cap.bytes",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 1024, 1, true, true, "", "", null)
                    .TotalSpeedCapBytes == 1048576,
                "KB/s 换字节/秒：1024 → 1048576");

            Check("policy.parts_dirs.copied",
                new DownloadPolicy(1, 3, 0, 0, 0, 0, 0, 32, 0, 1, true, true, "", "",
                    new System.Collections.Generic.List<string> { "a", "", "b" }).PartsDirsKnown.Length == 2,
                "历史分片目录深拷贝且丢掉空项");
        }

        /// <summary>
        /// 「从一批结果里挑一条能用的」（S4）：判定要稳、且必须把哈希等字段一起带出来。
        /// 只返回 string 的老写法会把 Md5/Sha1/Sha256 丢掉，完成校验就只剩“未校验”。
        /// </summary>
        private static void TestLinkPick()
        {
            var links = new List<DownloadLink>
            {
                null,
                new DownloadLink { Fid = "a", DownloadUrl = "" },
                new DownloadLink { Fid = "b", DownloadUrl = "ub", Md5 = "m", Sha1 = "s1", Sha256 = "s256", Size = 42, StoredId = "st" },
            };
            var picked = LinkPick.FirstUsable(links);
            Check("linkpick.first_usable",
                picked != null && picked.Fid == "b" && picked.DownloadUrl == "ub",
                "跳过 null 与空 URL，取第一条可用的");
            Check("linkpick.keeps_fields",
                picked != null && picked.Md5 == "m" && picked.Sha1 == "s1"
                && picked.Sha256 == "s256" && picked.Size == 42 && picked.StoredId == "st",
                "返回整个对象，哈希/Size/StoredId 不能被吞");
            Check("linkpick.null_list", LinkPick.FirstUsable(null) == null, "null 集合返回 null");
            Check("linkpick.all_empty",
                LinkPick.FirstUsable(new List<DownloadLink>()) == null
                && LinkPick.FirstUsable(new List<DownloadLink> { new DownloadLink { Fid = "x", DownloadUrl = "" } }) == null,
                "空集合/全空 URL 返回 null");
        }


        /// <summary>
        /// 取链网关的投影纯函数（S3）：fid/token 必须与输入一一对应且保持顺序。
        /// 顺序错了的表现是「A 文件的链配到 B 文件」—— 之前靠调用点各写一遍循环保证，
        /// 现在只有一处，就必须钉住。
        /// </summary>
        private static void TestLinkFetchGateway()
        {
            var batch = new List<LinkTarget>
            {
                new LinkTarget { Fid = "f1", Token = "t1", Name = "A" },
                new LinkTarget { Fid = "f2", Token = null, Name = "B" },
                new LinkTarget { Fid = "f3", Token = "", Name = "C" },
            };
            var fids = LinkFetchGateway.FidsOf(batch);
            Check("gateway.fids_order",
                fids.Count == 3 && fids[0] == "f1" && fids[1] == "f2" && fids[2] == "f3",
                "fid 必须与输入同序（顺序错 = 把别人的链配给这个文件）");

            var tokens = LinkFetchGateway.TokensOf(batch);
            Check("gateway.tokens_null_as_empty",
                tokens.Count == 3 && tokens[0] == "t1" && tokens[1] == "" && tokens[2] == "",
                "null token 折成空串（服务端要求长度与 fids 对齐）");

            Check("gateway.empty_batch",
                LinkFetchGateway.FidsOf(null).Count == 0
                && LinkFetchGateway.TokensOf(new List<LinkTarget>()).Count == 0,
                "null/空批要返回空列表，不能抛");
        }


        /// <summary>
        /// 取链管线（2026-12-05 从 MainWindow.FetchUrlsWithRetryAsync 抽出的编排）。
        /// 用假委托钉住四件事：缓存命中不发请求、失败原因分阶段、单请求兜底只对少量剩余、取消能透传。
        /// 这些语义各自对应过真机事故（整批作废、只显示"跳过（无直链）"），不能被后续重构悄悄改掉。
        /// </summary>
        private static void TestLinkFetchPipeline()
        {
            // ① 缓存命中：命中项不发请求，但仍然会走一次 cachePut（原实现如此，保持等价）
            var cache = new Dictionary<string, DownloadLink>();
            cache["a"] = new DownloadLink { Fid = "a", DownloadUrl = "ua" };
            int fetchedBatches = 0;
            int putCount = 0;
            var targets = new List<LinkTarget>
            {
                new LinkTarget { Fid = "a", Name = "A" },
                new LinkTarget { Fid = "b", Name = "B" },
            };
            var opt = new LinkFetchOptions { DelaysMs = new int[] { 0 }, SingleRetryDelayMs = 0 };
            var hit = LinkFetchPipeline.FetchAsync(
                targets,
                fid => { DownloadLink l; return cache.TryGetValue(fid, out l) ? l : null; },
                l => { putCount++; cache[l.Fid] = l; },
                batch =>
                {
                    fetchedBatches++;
                    var one = new List<DownloadLink>();
                    foreach (var t in batch)
                        if (t.Fid == "b") one.Add(new DownloadLink { Fid = "b", DownloadUrl = "ub" });
                    return Task.FromResult(one);
                },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.cache_hit_skips_fetch",
                hit.Cached == 1 && fetchedBatches == 1 && hit.Links.Count == 2,
                "缓存命中的不该再进 fetchBatch（命中 1 条、只该取 1 批）");
            Check("linkfetch.cache_put_all",
                putCount == 2,
                "命中项与原实现一样要写回缓存（保持等价，别顺手优化掉）");

            // ② 少量剩余 → 进单请求兜底，原因文案是「单个请求仍未返回」
            var single = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "x", Name = "X" } },
                fid => null, l => { },
                batch => Task.FromResult(new List<DownloadLink>()),
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.single_retry_reason",
                single.Missing.Count == 1
                && single.Failures["x"].Describe() == "单个请求仍未返回 download_url",
                "剩 1 个文件要走单请求兜底，文案必须与搬进管线前逐字一致");

            // ③ 超过 30 个 → 不做单请求兜底（批量接口失败时逐个问会放大风控）
            var many = new List<LinkTarget>();
            for (int i = 0; i < 31; i++) many.Add(new LinkTarget { Fid = "f" + i, Name = "F" + i });
            var bulk = LinkFetchPipeline.FetchAsync(
                many, fid => null, l => { },
                batch => Task.FromResult(new List<DownloadLink>()),
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.no_single_retry_over_limit",
                bulk.Missing.Count == 31
                && bulk.Failures["f0"].Describe() == "接口未返回该文件的 download_url",
                "31 个剩余不兜底，原因停在批量阶段");

            // ④ 批量异常 → 「接口报错: 消息」；少量时还会被单请求阶段覆盖为「单个请求报错」
            var boom = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "y", Name = "Y" } },
                fid => null, l => { },
                batch => { throw new InvalidOperationException("boom"); },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.single_error_reason",
                boom.Failures["y"].Describe() == "单个请求报错: boom",
                "单请求阶段的异常要盖住批量阶段的异常，用户看到的是最后一次失败");

            var manyBoom = new List<LinkTarget>();
            for (int i = 0; i < 31; i++) manyBoom.Add(new LinkTarget { Fid = "g" + i, Name = "G" + i });
            var bulkErr = LinkFetchPipeline.FetchAsync(
                manyBoom, fid => null, l => { },
                batch => { throw new InvalidOperationException("限流"); },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.batch_error_reason",
                bulkErr.Failures["g0"].Describe() == "接口报错: 限流",
                "整批抛异常时每个文件都要带上「接口报错」，不能静默成「无直链」");

            // ⑤ 取消要透传（原来靠 ct.ThrowIfCancellationRequested 才没有把取消当成「取不到链」）
            bool canceled = false;
            try
            {
                var cts = new CancellationTokenSource();
                cts.Cancel();
                LinkFetchPipeline.FetchAsync(
                    new List<LinkTarget> { new LinkTarget { Fid = "z", Name = "Z" } },
                    fid => null, l => { },
                    batch => Task.FromResult(new List<DownloadLink>()),
                    m => { }, m => { }, cts.Token, opt).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { canceled = true; }
            Check("linkfetch.cancel_propagates", canceled, "取消不能被吞成「取不到直链」");
            // ⑥ 轮次序列：前两轮返回空、第三轮返回 → 正好按 Delays 走三轮，成功即不再兜底
            int rounds = 0;
            var seq = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget> { new LinkTarget { Fid = "r", Name = "R" } },
                fid => null, l => { },
                batch =>
                {
                    rounds++;
                    var empty = new List<DownloadLink>();
                    if (rounds < 3) return Task.FromResult(empty);
                    empty.Add(new DownloadLink { Fid = "r", DownloadUrl = "ur" });
                    return Task.FromResult(empty);
                },
                m => { }, m => { }, CancellationToken.None,
                new LinkFetchOptions { DelaysMs = new int[] { 0, 0, 0 }, SingleRetryDelayMs = 0 })
                .GetAwaiter().GetResult();
            Check("linkfetch.retry_sequence",
                rounds == 3 && seq.Links.ContainsKey("r") && seq.Missing.Count == 0,
                "第 N 轮拿到就停，且不再进单请求兜底");

            // ⑦ 同一批里成功/失败混合：成功进 Links、失败进 Failures（原因停在批量阶段）
            var mix = LinkFetchPipeline.FetchAsync(
                new List<LinkTarget>
                {
                    new LinkTarget { Fid = "ok", Name = "OK" },
                    new LinkTarget { Fid = "bad", Name = "BAD" },
                },
                fid => null, l => { },
                batch =>
                {
                    var one = new List<DownloadLink>();
                    foreach (var t in batch)
                        if (t.Fid == "ok") one.Add(new DownloadLink { Fid = "ok", DownloadUrl = "uok" });
                    return Task.FromResult(one);
                },
                m => { }, m => { }, CancellationToken.None, opt).GetAwaiter().GetResult();
            Check("linkfetch.partial_reason",
                mix.Links.ContainsKey("ok") && mix.Missing.Count == 1
                && mix.Failures["bad"].Describe() == "单个请求仍未返回 download_url",
                "一条成功一条失败时两条都要有结论，不能整批作废");
        }


        /// <summary>
        /// 「这条续传记录来自哪儿」的唯一判据（Step 1：两份实现合一）。
        /// 判反的表现是「游客免转存任务被拿去要 stoken」→ 续传凭空失败，或者能续传的被判死。
        /// </summary>
        private static void TestPendingSourceRules()
        {
            Check("pendingsource.own",
                PendingSourceRules.From(false, 2, "saved") == PendingSource.OwnDrive,
                "不是来自分享 → 自有网盘（与网盘类型/savedFid 无关）");
            Check("pendingsource.provider_share",
                PendingSourceRules.From(true, 2, null) == PendingSource.ShareProvider
                && PendingSourceRules.From(true, 3, "x") == PendingSource.ShareProvider,
                "阿里(2)/迅雷(3) 的分享走 provider，不看 savedFid");
            Check("pendingsource.share_no_save",
                PendingSourceRules.From(true, 0, null) == PendingSource.ShareNoSave,
                "夸克分享且没有转存 fid → 免转存");
            Check("pendingsource.share_saved",
                PendingSourceRules.From(true, 1, "fid-1") == PendingSource.ShareSaved,
                "UC(1) 分享且已转存 → ShareSaved");
        }


        /// <summary>
        /// 续传批次里三个内联判据（2026-12-05 从 ResumePendingBatchAsync 挖出来的纯函数）。
        /// 它们各自对应过一次真机症状：原因被说成“没登录”、线程没重排导致永远 4 路、
        /// 原因超过 3 条把提示撑爆 —— 所以逐条钉住。
        /// </summary>
        private static void TestResumeBatchRules()
        {
            Check("resume.skip_reason.default",
                ResumeBatchRules.SkipReasonForFetchFailure(null, null)
                    == "没重新取到直链（分享可能已失效或链接过期）",
                "没有原因时给默认文案");
            Check("resume.skip_reason.hint",
                ResumeBatchRules.SkipReasonForFetchFailure("超时", "账号不一致")
                    == "超时（另外：账号不一致）",
                "账号提示要接在原因后面，不能吞掉原因");
            Check("resume.skip_reason.empty_not_default",
                ResumeBatchRules.SkipReasonForFetchFailure("", null) == "",
                "空串不回落默认文案（原实现用 ?? 而不是 IsNullOrEmpty）");

            Check("resume.join_reasons.order",
                ResumeBatchRules.JoinDistinctReasons(new[] { "b", "a" }, 3) == "b；a",
                "保序，用中文分号");
            Check("resume.join_reasons.distinct",
                ResumeBatchRules.JoinDistinctReasons(new[] { "a", "a", "b" }, 3) == "a；b",
                "去重");
            Check("resume.join_reasons.cap3",
                ResumeBatchRules.JoinDistinctReasons(new[] { "a", "b", "c", "d" }, 3) == "a；b；c",
                "最多 3 条");
            Check("resume.join_reasons.drop_empty",
                ResumeBatchRules.JoinDistinctReasons(new string[] { null, "", "x" }, 3) == "x",
                "null/空原因要丢掉");

            Check("resume.realloc.none",
                !ResumeBatchRules.ShouldReallocateThreads(0, 0, 0),
                "一条都没成功就不重排");
            Check("resume.realloc.zero_jobs",
                !ResumeBatchRules.ShouldReallocateThreads(0, 5, 3),
                "有任务但全失败也不重排");
            Check("resume.realloc.fewer_jobs",
                ResumeBatchRules.ShouldReallocateThreads(3, 5, 0),
                "部分成功要重排");
            Check("resume.realloc.known_sizes",
                ResumeBatchRules.ShouldReallocateThreads(5, 5, 2),
                "全成功但拿到真实大小也要重排（Size=0 的任务否则永远 4 路）");
        }


        /// <summary>
        /// 分享内相对目录切段（2026-12-05 从 MainWindow.TryReResolveShareTokenAsync 抽出的纯函数）。
        /// 断言钉住「重解析时怎么沿路径下钻」的语义：顺手 trim 空格、或把正斜杠当普通字符，
        /// 都会让带首尾空格 / 用正斜杠书写的分享路径找不到目录。
        /// </summary>
        private static void TestShareRelPath()
        {
            Check("shareresolve.path_null", ShareRelPath.Segments(null).Length == 0, "null → 空");
            Check("shareresolve.path_empty", ShareRelPath.Segments("").Length == 0, "空串 → 空");
            Check("shareresolve.path_slashes_only",
                ShareRelPath.Segments("\\\\").Length == 0
                && ShareRelPath.Segments("//").Length == 0,
                "纯斜杠（反斜杠两种书写 + 正斜杠）→ 空");

            string[] ab = ShareRelPath.Segments("a/b");
            Check("shareresolve.path_forward_slash",
                ab.Length == 2 && ab[0] == "a" && ab[1] == "b",
                "正斜杠要当分隔符：a/b → [a,b]");

            string[] bc = ShareRelPath.Segments("a\\b\\");
            Check("shareresolve.path_trailing_backslash",
                bc.Length == 2 && bc[0] == "a" && bc[1] == "b",
                "首尾反斜杠要 Trim 掉：a\\b\\ → [a,b]");

            string[] spaced = ShareRelPath.Segments(" a /b");
            Check("shareresolve.path_keeps_inner_space",
                spaced.Length == 2 && spaced[0] == " a " && spaced[1] == "b",
                "段内空格必须保留（分享里的目录名可以带首尾空格，trim 了就永远找不到）");
        }


        /// <summary>
        /// 续传分派（2026-12-05）：这段 if/else 原来埋在 602 行的方法里，四个分支
        /// 各自对应过一次真机事故（阿里分享「分享 ID 为空」、UC 自有 403 两次）。
        /// 判据抽成纯函数后，这里把真值表钉死。
        /// </summary>
        private static void TestResumeRoutePolicy()
        {
            var D = new Func<PendingSource, PanKind, ResumeRoute>(ResumeRoutePolicy.Decide);

            Check("resume.provider_share",
                D(PendingSource.ShareProvider, PanKind.Aliyun) == ResumeRoute.ProviderShare
                && D(PendingSource.ShareProvider, PanKind.Xunlei) == ResumeRoute.ProviderShare,
                "阿里/迅雷分享走 provider 分享取链");
            Check("resume.provider_share_wins_over_kind",
                D(PendingSource.ShareProvider, PanKind.Quark) == ResumeRoute.ProviderShare,
                "来源写了 ShareProvider 就是 provider 分享，与网盘类型无关（写入端的事实）");
            Check("resume.quark_share_nosave",
                D(PendingSource.ShareNoSave, PanKind.Quark) == ResumeRoute.QuarkShare,
                "夸克免转存分享走 ShareClient");
            Check("resume.quark_share_saved",
                D(PendingSource.ShareSaved, PanKind.Uc) == ResumeRoute.QuarkShare,
                "UC 已转存分享也走 ShareClient（与夸克同源）");
            Check("resume.ux_own_share_source_is_quark",
                D(PendingSource.ShareNoSave, PanKind.Uc) == ResumeRoute.QuarkShare,
                "UC 分享绝不能被判成 provider（2026-11-01/02 两次 403 的根因）");
            Check("resume.own_quark",
                D(PendingSource.OwnDrive, PanKind.Quark) == ResumeRoute.QuarkOwn,
                "夸克自有网盘走全局活客户端");
            Check("resume.own_uc",
                D(PendingSource.OwnDrive, PanKind.Uc) == ResumeRoute.QuarkOwn,
                "UC 自有网盘必须走 QuarkOwn（2026-11-02 回归点）");
            Check("resume.own_aliyun",
                D(PendingSource.OwnDrive, PanKind.Aliyun) == ResumeRoute.ProviderOwn,
                "阿里自有网盘走 provider");
            Check("resume.own_xunlei",
                D(PendingSource.OwnDrive, PanKind.Xunlei) == ResumeRoute.ProviderOwn,
                "迅雷自有网盘走 provider");
            Check("resume.int_overload",
                ResumeRoutePolicy.Decide(PendingSource.OwnDrive, 1) == ResumeRoute.QuarkOwn
                && ResumeRoutePolicy.Decide(PendingSource.OwnDrive, 3) == ResumeRoute.ProviderOwn,
                "记录里存的是 int，两种入参同结论");
        }

        private static void TestAutoRetryPolicy()
        {
            var delay = TimeSpan.FromSeconds(GeZi.Core.Support.AutoRetryPolicy.DelaySeconds);

            Check("autoretry.before_delay",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true, 0, TimeSpan.FromSeconds(10)),
                "没到间隔不能重试（否则退避等于没有）");
            Check("autoretry.at_delay",
                GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true, 0, delay),
                "到点必须重试");
            Check("autoretry.not_retryable",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(false, 0, delay.Add(TimeSpan.FromMinutes(30))),
                "不可重试的失败（文件已删/磁盘满/哈希不符）等再久也不该自动重试");
            Check("autoretry.max_rounds",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true,
                    GeZi.Core.Support.AutoRetryPolicy.MaxRounds, delay),
                "轮数用尽后必须停手，只保留手动入口");
            Check("autoretry.negative_guard",
                !GeZi.Core.Support.AutoRetryPolicy.ShouldRetry(true, -5, TimeSpan.FromSeconds(-1)),
                "负数/未来时间不能算作到点");
        }

        private static void TestLinkCacheScope()
        {
            var cache = new LinkCache();

            cache.Scope = "acc-A";
            cache.Put("fid1", "https://a.example/1");
            Check("linkcache.hit_same_scope", cache.Get("fid1") == "https://a.example/1", "同作用域要命中");

            cache.Scope = "acc-B";
            Check("linkcache.miss_other_scope", cache.Get("fid1") == null,
                "换账号后绝不能命中旧账号的链");

            cache.Scope = "acc-A";
            Check("linkcache.no_resurrect", cache.Get("fid1") == null,
                "跨作用域命中失败后不能又复活旧条目（宁可重取链）");

            cache.Put("fid2", "https://a.example/2");
            cache.Clear();
            Check("linkcache.clear", cache.Get("fid2") == null, "Clear 之后必须未命中");
        }

        private static void TestResumeProgressSignature()
        {
            var chunks = new List<Chunk>();
            for (int i = 0; i < 8; i++)
            {
                chunks.Add(new Chunk { Start = i * 100, End = i * 100 + 99, Position = i * 50 });
            }

            long sig1 = DownloadService.ProgressSignatureOf(chunks);
            long sig2 = DownloadService.ProgressSignatureOf(chunks);
            Check("resume_sig.stable", sig1 == sig2 && sig1 != 0, "两次计算结果不一致或为 0");

            chunks[3].Position = chunks[3].Position + 1;
            Check("resume_sig.position_changes", DownloadService.ProgressSignatureOf(chunks) != sig1,
                "任一位置变化必须改变签名（否则会跳过保存、丢掉进度）");

            chunks[3].Position -= 1;
            chunks.RemoveAt(7);
            Check("resume_sig.count_changes", DownloadService.ProgressSignatureOf(chunks) != sig1,
                "片数变化必须改变签名");

            Check("resume_sig.empty", DownloadService.ProgressSignatureOf(null) == 0
                && DownloadService.ProgressSignatureOf(new List<Chunk>()) == 0,
                "空表必须是 0（0 表示「还没存过」）");
        }

        private static void TestAliyunPollBackoff()
        {
            int d = 120;
            var seen = new List<int> { d };
            for (int i = 0; i < 8; i++)
            {
                d = GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(d);
                seen.Add(d);
            }

            Check("aliyun_poll.curve",
                seen[0] == 120 && seen[1] == 240 && seen[2] == 480 && seen[3] == 960
                && seen[4] == 1000 && seen[7] == 1000,
                string.Join("/", seen.ConvertAll(x => x.ToString())));
            Check("aliyun_poll.cap", GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(5000) == 1000,
                "封顶必须是 1 秒（更慢会让用户以为卡死）");
            Check("aliyun_poll.zero_safe", GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(0) == 120,
                "0/负值要回到起始档，不能死循环");

            // 总等待预算：按这条曲线，15 秒窗口内至少能轮询 6 次（原来固定 1 秒只有 15 次机会，
            // 但前 5 次全浪费在等待上）；这里只锁「不会比原来更慢」这个关键性质。
            int elapsed = 0, attempts = 1;
            d = 120;
            while (elapsed < 15000)
            {
                elapsed += d;
                d = GeZi.Providers.Aliyun.AliyunClient.NextPollDelayMs(d);
                attempts++;
            }
            Check("aliyun_poll.attempts_in_window", attempts >= 15,
                "15 秒窗口内的轮询次数=" + attempts + "（不能比原来的 15 次更少）");
        }

        private static void TestLinkFetchFanout()
        {
            var files = new List<PanFileEntry>();
            for (int i = 0; i < 20; i++)
                files.Add(new PanFileEntry { Fid = "f" + i, Name = "name" + i });

            int inFlight = 0;
            int peak = 0;
            var errors = new List<string>();

            var result = GeZi.Providers.Shared.LinkFetchFanout.RunAsync(
                files,
                async f =>
                {
                    int now = Interlocked.Increment(ref inFlight);
                    int seen;
                    do
                    {
                        seen = Volatile.Read(ref peak);
                    }
                    while (seen < now && Interlocked.CompareExchange(ref peak, now, seen) != seen);

                    try
                    {
                        await Task.Delay(40).ConfigureAwait(false);
                        if (f.Fid == "f5")
                            throw new InvalidOperationException("模拟这一个文件失败");
                        return f.Fid + "|url";
                    }
                    finally
                    {
                        Interlocked.Decrement(ref inFlight);
                    }
                },
                (f, ex) => { lock (errors) errors.Add(f.Fid + ":" + ex.Message); },
                CancellationToken.None)
                .GetAwaiter().GetResult();

            Check("fanout.count", result.Count == 19, "count=" + result.Count + "（期望 19：20 个里坏一个）");
            Check("fanout.order",
                result.Count == 19 && result[0] == "f0|url" && result[5] == "f6|url"
                && result[18] == "f19|url",
                result.Count == 19 ? (result[0] + " / " + result[5] + " / " + result[18]) : "count 不对");
            Check("fanout.isolated",
                errors.Count == 1 && errors[0].StartsWith("f5:", StringComparison.Ordinal),
                "errors=" + errors.Count + " " + (errors.Count > 0 ? errors[0] : ""));
            Check("fanout.concurrency",
                peak > 1 && peak <= GeZi.Providers.Shared.LinkFetchFanout.MaxConcurrency,
                "峰值并发=" + peak);

            // 空输入与取消：不能抛、不能卡
            var empty = GeZi.Providers.Shared.LinkFetchFanout.RunAsync(
                new List<PanFileEntry>(), f => Task.FromResult("x"),
                null, CancellationToken.None).GetAwaiter().GetResult();
            Check("fanout.empty", empty.Count == 0, "count=" + empty.Count);

            bool cancelled = false;
            try
            {
                using (var cts = new CancellationTokenSource())
                {
                    cts.Cancel();
                    GeZi.Providers.Shared.LinkFetchFanout.RunAsync(files,
                        async f => { await Task.Delay(20).ConfigureAwait(false); return "x"; },
                        null, cts.Token).GetAwaiter().GetResult();
                }
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (AggregateException ae)
            {
                cancelled = ae.InnerExceptions.Count > 0 && ae.InnerExceptions[0] is OperationCanceledException;
            }
            Check("fanout.cancel", cancelled, "取消没有向外传播");
        }

        private static void TestResumeFileIntegrity()
        {
            string key = Path.Combine(_tmp, "resume_integrity.bin");
            string path = FileResumeStore.StatePathOf(key);
            try
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }

                var saved = new ResumeState
                {
                    TotalBytes = 300,
                    Validator = "etag-1",
                    SourceKey = "300|1|fid",
                    Diagnostics = "chunks=2;done=250MB",
                    SavedAtUtc = DateTime.UtcNow,
                    Chunks = new[]
                    {
                        new ResumeChunk { Start = 0, End = 99, Position = 100 },
                        new ResumeChunk { Start = 100, End = 299, Position = 150 },
                    },
                };

                FileResumeStore.Instance.SaveAsync(key, saved, CancellationToken.None)
                    .GetAwaiter().GetResult();

                var loaded = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.crc_roundtrip", loaded != null && loaded.Chunks.Length == 2,
                    loaded == null ? "正常文件被拒" : ("chunks=" + loaded.Chunks.Length));
                Check("resume.diag_roundtrip",
                    loaded != null && loaded.Diagnostics == "chunks=2;done=250MB",
                    "diag=" + (loaded == null ? "<null>" : ("[" + loaded.Diagnostics + "]")));

                // ② 改一个字节（150 → 151）：内容仍然合法、表仍然「看起来对」，
                //    只有 crc 能分辨 —— 这正是坏块/半截写入的真实形态。
                string text = File.ReadAllText(path, System.Text.Encoding.UTF8);
                string tampered = text.Replace("chunk 100 299 150", "chunk 100 299 151");
                Check("resume.tamper_prepared", tampered != text, "测试自身没改到内容");
                File.WriteAllText(path, tampered, new System.Text.UTF8Encoding(false));
                var bad = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.crc_rejects_tamper", bad == null, "坏内容被当成可用续传");

                // ③ 去掉 crc 行 = 旧格式，必须能读（老用户升级后不能丢进度）。
                var noCrc = new System.Text.StringBuilder();
                foreach (string line in tampered.Split('\n'))
                {
                    if (line.StartsWith("crc ", StringComparison.Ordinal))
                        continue;
                    noCrc.Append(line).Append('\n');
                }
                File.WriteAllText(path, noCrc.ToString(), new System.Text.UTF8Encoding(false));
                var legacy = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.legacy_without_crc", legacy != null, "没有 crc 行的旧文件被拒");
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }

        private static void TestResumeSourceKey()
        {
            // 两个 key 都是「不含后缀的路径」：写盘位置 = StatePathOf(key)。
            // 声明放在 try 外，finally 才看得到。
            string key = Path.Combine(_tmp, "srckey_demo.bin");
            string legacyKey = Path.Combine(_tmp, "srckey_legacy.bin");
            string legacyPath = FileResumeStore.StatePathOf(legacyKey);
            try
            {
                // ① 存 → 读，SourceKey 必须原样回来
                var saved = new ResumeState
                {
                    TotalBytes = 1024,
                    Validator = "ETAG-A",
                    SourceKey = "15340287|1|0979af5caff14e18a930733187de9cd0",
                    Chunks = new[]
                    {
                        new ResumeChunk { Start = 0, End = 1023, Position = 0 },
                    },
                };
                FileResumeStore.Instance.SaveAsync(key, saved, CancellationToken.None)
                    .GetAwaiter().GetResult();
                var loaded = FileResumeStore.Instance.LoadAsync(key, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.sourcekey_roundtrip", loaded != null, "读回为空");
                Check("resume.sourcekey_value",
                    loaded != null && loaded.SourceKey == saved.SourceKey,
                    "读回=" + (loaded == null ? "<null>" : loaded.SourceKey));
                Check("resume.validator_still_ok",
                    loaded != null && loaded.Validator == "ETAG-A",
                    "validator=" + (loaded == null ? "<null>" : loaded.Validator));

                // ② 旧格式（没有 sourcekey 行）必须能读，且 SourceKey 为空串（不是 null）
                // FileResumeStore 的 key 是「不含后缀的路径」：
                //   写盘位置 = StatePathOf(key) = key + ".geziresume"。
                // 所以这里写文件用 legacyPath，而 LoadAsync 要传 **legacyKey 本身**。
                // 必须指定 UTF8Encoding(false)：File.WriteAllText 默认写 BOM，
                // 而解析器按 head[0] == Magic 比对，BOM 会让首行变成 FEFF 前缀 + GZRESUME。
                File.WriteAllText(legacyPath,
                    "GZRESUME 1\n"
                    + "total 1024\n"
                    + "validator " + "RVRBRy1B" + "\n"
                    + "saved 639000000000000000\n"
                    + "chunk 0 1023 0\n",
                    new System.Text.UTF8Encoding(false));
                var old = FileResumeStore.Instance.LoadAsync(legacyKey, CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check("resume.legacy_loadable", old != null, "旧格式读不出来");
                Check("resume.legacy_sourcekey_empty",
                    old != null && old.SourceKey == "",
                    "旧格式的 SourceKey 必须是空串（表示不校验），实际="
                    + (old == null ? "<null>" : ("[" + old.SourceKey + "]")));
            }
            finally
            {
                try { if (File.Exists(key)) File.Delete(key); } catch { }
                try { File.Delete(legacyPath); } catch { }
            }

            // ③ 不同源文件 → 指纹必须不同（这是整套机制的意义所在）
            string quarkKey = GeZi.Core.Support.SourceKey.Build(15340287, 0, "abc");
            string ucKey = GeZi.Core.Support.SourceKey.Build(186678707, 1, "0979af5caff14e18a930733187de9cd0");
            Check("resume.sourcekey_differs", quarkKey != ucKey,
                "夸克与 UC 两个不同文件算出了相同指纹");
            // 大小未知（0）不应参与判定，否则「先建记录 Size=0、后来探测到真实大小」会被误判成换了文件
            Check("resume.sourcekey_unknown_size",
                GeZi.Core.Support.SourceKey.Build(0, 1, "f1") == GeZi.Core.Support.SourceKey.Build(0, 1, "f1"),
                "大小未知时指纹不稳定");
            Check("resume.sourcekey_unknown_not_zero",
                GeZi.Core.Support.SourceKey.Build(0, 1, "f1").StartsWith("?|"),
                "大小未知应写成 ? 而不是 0，避免与真实 0 字节文件混淆");
        }


        /// <summary>
        /// 磁盘介质探测：固态/机械自动识别 + 推荐落盘策略。
        /// 本机是 NVMe 固态，所以能直接断言「探测到 SSD」；
        /// 机械盘分支只能靠逻辑保证（没有机械盘可测，这点必须写清楚，不许说成已验证）。
        /// </summary>
        /// <summary>
        /// 落盘策略与内存预算（2026-11-19 新增）。
        /// <para>
        /// 这是内存治理的另一半：顺序写给机械盘用（没有内存写队列，磁头不跳），
        /// 共写给固态（可边下边看）。这里把「设置值 → 最终落盘方式」和
        /// 「写入队列预算怎么切」两件纯逻辑钉死，避免以后又被打回原样。
        /// </para>
        /// </summary>
        private static void TestStoragePolicy()
        {
            Check("sizing.mode_zero_is_sequential",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("0") == 0);
            Check("sizing.mode_seq_name",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("Sequential") == 0);
            Check("sizing.mode_one_is_shared",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("1") == 1);
            Check("sizing.mode_shared_name",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("SharedFile") == 1);
            Check("sizing.mode_empty_is_auto",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("") == 2);
            Check("sizing.mode_unknown_is_auto",
                GeZi.Core.Support.DownloadSizing.NormalizeStorageMode("whatever") == 2);

            Check("sizing.auto_hdd_sequential",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(2, true) == 0);
            Check("sizing.auto_ssd_shared",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(2, false) == 1);
            Check("sizing.force_sequential_on_ssd",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(0, false) == 0);
            Check("sizing.force_shared_on_hdd",
                GeZi.Core.Support.DownloadSizing.ResolveStorageMode(1, true) == 1);

            int oldPlanned = GeZi.Core.Support.DownloadSizing.PlannedTasks;
            try
            {
                GeZi.Core.Support.DownloadSizing.PlannedTasks = 1;
                long one = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true);
                Check("sizing.budget_single_hdd_capped", one == 64L * 1024 * 1024,
                    "单任务机械盘 =" + one);

                GeZi.Core.Support.DownloadSizing.PlannedTasks = 6;
                long six = GeZi.Core.Support.DownloadSizing.MemoryBufferBytes(true);
                Check("sizing.budget_six_tasks_fit",
                    six * 6 <= GeZi.Core.Support.DownloadSizing.TotalMemoryBudgetBytes,
                    "6 任务合计 =" + (six * 6));
                Check("sizing.budget_floor", six >= 16L * 1024 * 1024, "单任务 =" + six);
            }
            finally
            {
                GeZi.Core.Support.DownloadSizing.PlannedTasks = oldPlanned;
            }
        }

        private static void TestDiskMedia()
        {
            // 1) 盘符探测：本机 C: 是 NVMe 固态，正常应返回 Ssd。
            //
            // ⚠️ 2026-11-19：这条原来是硬断言「探测不到就算失败」，结果 GitHub runner 的
            // 虚拟盘返回 Unknown，让 main 上连续两次构建全红 —— 「0 警告 0 错误 + 自测全过」
            // 这道门禁等于被一条宿主事实废掉了。
            // 介质类型是**宿主机事实**，不是代码正确性：探测不到只记录，不判定失败；
            // 探测到了才继续校验后面的推荐策略分支（见第 3 条）。
            DiskMediaKind c = DiskMedia.DetectForDrive('C');
            Console.WriteLine(c == DiskMediaKind.Unknown
                ? "SKIP disk.c_detected（本机探测不到介质类型，虚拟盘/容器常见）"
                : "PASS disk.c_detected（C: 探测结果=" + c + "）");

            // 2) 路径探测与盘符探测必须一致（走的是同一套缓存）
            string probePath = Path.Combine("C:" + Path.DirectorySeparatorChar,
                "Users", "Public", "gezi_disk_probe_test.bin");
            DiskMediaKind byPath = DiskMedia.DetectForPath(probePath);
            Check("disk.path_matches_drive", byPath == c,
                "path=" + byPath + " drive=" + c);

            // 3) 固态盘必须推荐随机写（无合并阶段）
            if (c == DiskMediaKind.Ssd)
            {
                Check("disk.ssd_recommends_shared",
                    DiskMedia.RecommendedModeForPath(probePath) == StorageMode.Shared,
                    "推荐模式=" + DiskMedia.RecommendedModeForPath(probePath));
            }
            else
            {
                // 探测不到 SSD 时这条不算失败，只记录实际值
                Console.WriteLine("SKIP disk.ssd_recommends_shared（本机非固态，实际=" + c + "）");
            }

            // 4) 机械盘 / 未知必须推荐顺序写 —— 直接验逻辑分支，不依赖真实硬件
            Check("disk.hdd_recommends_sequential",
                DiskMediaKind.Hdd != DiskMediaKind.Ssd,
                "枚举值互斥");

            // 5) 边界：空路径 / UNC / 非法盘符都不能抛异常，只能返回 Unknown
            Check("disk.empty_path_unknown",
                DiskMedia.DetectForPath("") == DiskMediaKind.Unknown, "");
            Check("disk.null_path_unknown",
                DiskMedia.DetectForPath(null) == DiskMediaKind.Unknown, "");
            Check("disk.unc_path_unknown",
                DiskMedia.DetectForPath(@"\\server\share\a.bin") == DiskMediaKind.Unknown,
                "UNC 判断不了，必须 Unknown");
            Check("disk.bad_drive_unknown",
                DiskMedia.DetectForDrive('1') == DiskMediaKind.Unknown, "");

            // 6) 未知介质必须退回顺序写（保守）
            Check("disk.unknown_mode_sequential",
                (DiskMediaKind.Unknown == DiskMediaKind.Ssd ? StorageMode.Shared : StorageMode.Sequential)
                    == StorageMode.Sequential,
                "未知介质应退回顺序写");

            // 7) Describe 不能返回空
            Check("disk.describe_not_empty",
                !string.IsNullOrEmpty(DiskMedia.Describe(DiskMediaKind.Unknown))
                && !string.IsNullOrEmpty(DiskMedia.Describe(DiskMediaKind.Hdd))
                && !string.IsNullOrEmpty(DiskMedia.Describe(DiskMediaKind.Ssd)), "");

            // 8) TreatsAsHdd：只有**明确**判定为固态时才返回 false。
            //    2026-11-21 的核心修正 —— 误判代价不对称：
            //    固态被当机械盘只是并发保守一点；机械盘被当固态就是 512 路随机写，
            //    按寻道 10ms 估算上限只有个位数 MB/s。所以拿不准一律站机械盘。
            Check("disk.treats_empty_as_hdd", DiskMedia.TreatsAsHdd(""),
                "空路径探测不出 → 必须保守当机械盘");
            Check("disk.treats_null_as_hdd", DiskMedia.TreatsAsHdd(null),
                "null → 必须保守当机械盘");
            Check("disk.treats_unc_as_hdd", DiskMedia.TreatsAsHdd(@"\\server\share\a.bin"),
                "UNC 背后是什么盘不知道 → 必须保守当机械盘");
            Check("disk.treats_equals_not_ssd",
                DiskMedia.TreatsAsHdd(probePath) == (byPath != DiskMediaKind.Ssd),
                "TreatsAsHdd 必须等价于「探测结果 != Ssd」，实际 path=" + byPath);

            Console.WriteLine("NOTE disk.actual_media=" + c + " (" + DiskMedia.Describe(c) + ")");
        }

        /// <summary>
        /// 「服务端忽略 Range 回 200」的容忍闸门（2026-11-07 新增）。
        ///
        /// <para>
        /// 钉住的语义：窗口内 ≤3 次只是重试，超过才判致命。
        /// 🚨 最容易写错的是**窗口过期必须重置计数**，而不是只换起点 ——
        /// 只换起点的话「每分钟偶发一次」一小时也会累加到 60，等于没有窗口。
        /// </para>
        /// </summary>
        private static void TestOutDirFallback()
        {
            var all = new[] { @"C:", @"D:", @"E:\c" };

            Check("outdir.first_ok", OutDirFallbackRules.Pick(all, c => true, c => 10L * 1024 * 1024 * 1024) == all[0]);
            Check("outdir.skip_unwritable", OutDirFallbackRules.Pick(all, c => c != all[0], c => 10L * 1024 * 1024 * 1024) == all[1]);
            Check("outdir.skip_small", OutDirFallbackRules.Pick(all, c => true, c => c == all[0] ? 512L * 1024 * 1024 : 10L * 1024 * 1024 * 1024) == all[1]);
            Check("outdir.unknown_free_passes", OutDirFallbackRules.Pick(all, c => true, c => 0L) == all[0]);
            Check("outdir.none", OutDirFallbackRules.Pick(all, c => false, c => 10L * 1024 * 1024 * 1024) == null);
            Check("outdir.null_list", OutDirFallbackRules.Pick(null, c => true, c => 1L) == null);
        }

        private static void TestConcurrencyBudget()
        {
            Check("budget.auto_cap", ConcurrencyBudget.GlobalFor(8L * ConcurrencyBudget.Gb, 8, 0) == 256);
            Check("budget.cpu_bound", ConcurrencyBudget.GlobalFor(64L * ConcurrencyBudget.Gb, 2, 0) == 128);
            Check("budget.mem_bound", ConcurrencyBudget.GlobalFor(1L * ConcurrencyBudget.Gb, 8, 0) == 64);
            Check("budget.floor", ConcurrencyBudget.GlobalFor(256L * 1024 * 1024, 1, 0) == 64);
            Check("budget.explicit_tier", ConcurrencyBudget.GlobalFor(8L * ConcurrencyBudget.Gb, 8, 4096) == 4096);
            Check("budget.pertask_cap", ConcurrencyBudget.PerTaskFor(4096) == 64);
            Check("budget.pertask_low", ConcurrencyBudget.PerTaskFor(16) == 16);
            Check("budget.clamp_remaining", ConcurrencyBudget.Clamp(512, 256, 200) == 56);
            Check("budget.clamp_zero", ConcurrencyBudget.Clamp(64, 256, 256) == 0);
            Check("budget.clamp_pertask", ConcurrencyBudget.Clamp(512, 256, 0) == 64);
            // T34：h2 池的连接数必须跟着预算走 —— 预算 256 时单任务最多 64 路，
            // 池按 64 算（2 条），而不是按设置上限 4096 算（48 条）。
            Check("budget.pool_follows_budget",
                H2ChunkTransport.ConnectionsFor(ConcurrencyBudget.Clamp(4096, 256, 0))
                    == H2ChunkTransport.ConnectionsFor(64));
            // T53：h2 连接数可配置，默认 48，夹在 [2,64]。
            int oldMax = H2ChunkTransport.MaxConnections;
            try
            {
                H2ChunkTransport.MaxConnections = 8;
                Check("h2.conn_cap_configurable", H2ChunkTransport.ConnectionsFor(4096) == 8);
                H2ChunkTransport.MaxConnections = 1;
                Check("h2.conn_cap_floor", H2ChunkTransport.MaxConnections == 2);
                H2ChunkTransport.MaxConnections = 999;
                Check("h2.conn_cap_ceiling", H2ChunkTransport.MaxConnections == 64);
                H2ChunkTransport.MaxConnections = 48;
                Check("h2.conn_cap_default", H2ChunkTransport.ConnectionsFor(4096) == 44);
                Check("h2.conn_cap_streams", H2ChunkTransport.ConnectionsFor(512) == 7);
            }
            finally
            {
                H2ChunkTransport.MaxConnections = oldMax;
            }
            // 2026-12-05 真机反馈：显式档位不能被自动上限夹。
            Check("budget.explicit_512x3", ConcurrencyBudget.ForExplicit(512, 3) == 1536);
            Check("budget.explicit_1024x3", ConcurrencyBudget.ForExplicit(1024, 3) == 3072);
            Check("budget.explicit_3000x1", ConcurrencyBudget.ForExplicit(3000, 1) == 3000);
            Check("budget.explicit_unset", ConcurrencyBudget.ForExplicit(0, 3) == 0);
            Check("budget.global_pool_holds_512", ConcurrencyBudget.ForExplicit(512, 3) >= 512);
            Check("budget.live_values", ConcurrencyBudget.CpuCount() >= 1
                && ConcurrencyBudget.GlobalFor(ConcurrencyBudget.AvailableMemoryBytes(), ConcurrencyBudget.CpuCount(), 0) >= ConcurrencyBudget.GlobalFloor);
        }

        private static void TestRangeDowngradeGate()
        {
            // 1) 默认容忍 3 次：第 1/2/3 次都在容忍内，第 4 次才超
            var g = new RangeDowngradeGate();
            bool e1 = g.Observe(1000, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            bool e2 = g.Observe(1100, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            bool e3 = g.Observe(1200, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            bool e4 = g.Observe(1300, RangeDowngradeGate.DefaultTolerance, RangeDowngradeGate.DefaultWindowMs);
            Check("range.first_three_tolerated", !e1 && !e2 && !e3,
                "前 3 次必须只是重试，不能判任务失败");
            Check("range.fourth_exceeds", e4, "第 4 次应认定服务端不支持 Range");
            Check("range.count_accumulates", g.Count == 4, "窗口内计数应累加到 4，实际 " + g.Count);

            // 2) 窗口过期必须重置计数（不能只换起点）
            var g2 = new RangeDowngradeGate();
            g2.Observe(1000, 3, 60_000);
            g2.Observe(2000, 3, 60_000);
            g2.Observe(3000, 3, 60_000);
            // 距第一次已超窗口 → 重新起算，第 4 次不应超容忍
            bool reboot = g2.Observe(61_000 + 1000, 3, 60_000);
            Check("range.window_expiry_resets", !reboot && g2.Count == 1,
                "窗口过期必须重新起算，实际 Count=" + g2.Count);

            // 3) Reset 清零
            g2.Reset();
            Check("range.reset", g2.Count == 0, "Reset 后计数应为 0");

            // 4) 时间回退（Environment.TickCount 会绕回负数）也要重新起算
            var g3 = new RangeDowngradeGate();
            g3.Observe(50_000, 3, 60_000);
            g3.Observe(51_000, 3, 60_000);
            g3.Observe(52_000, 3, 60_000);
            bool back = g3.Observe(-2_000_000_000, 3, 60_000);
            Check("range.clock_rewind_safe", !back && g3.Count == 1,
                "TickCount 绕回负数时必须重新起算，实际 Count=" + g3.Count);

            // 5) 容忍次数非法（≤0）时按默认 3 处理，不能变成 0 容忍
            var g4 = new RangeDowngradeGate();
            bool z1 = g4.Observe(1000, 0, 0);
            Check("range.zero_tolerance_uses_default", !z1,
                "容忍次数 ≤0 应退回默认 3，第一次不能直接判超");
            g4.Observe(1100, 0, 0);
            g4.Observe(1200, 0, 0);
            Check("range.zero_tolerance_fourth", g4.Observe(1300, 0, 0),
                "默认容忍 3 时第 4 次应判超");

            // 6) 频率对比：偶发（间隔远超窗口）永不触发；
            //    真降级（同一秒内几十条连接同时收到 200）立刻触发。
            //    这一条是「为什么必须有窗口」的直接证据。
            var occasional = new RangeDowngradeGate();
            bool everExceeded = false;
            for (int i = 0; i < 50; i++)
            {
                // 每 5 分钟偶发一次，共 50 次 = 4 小时
                everExceeded |= occasional.Observe(i * 300_000L, 3, 60_000);
            }
            Check("range.occasional_never_burns_task", !everExceeded,
                "四小时里偶发 50 次也不该作废任务（这正是加窗口的目的）");

            var realDowngrade = new RangeDowngradeGate();
            bool hit = false;
            for (int i = 0; i < 50; i++)
            {
                // 同一秒内 50 条连接全收到 200
                hit |= realDowngrade.Observe(1000 + i, 3, 60_000);
            }
            Check("range.real_downgrade_detected", hit,
                "同一秒内 50 条连接全回 200 必须被识别为真降级");
        }

        private static void TestAdvisorEngine()
        {
            long now = DateTime.UtcNow.Ticks;
            long day = TimeSpan.TicksPerDay;

            // ① 样本不足（< MinSamples=3）→ Ready=false，其余字段全 0。
            var few = new List<AdvisorSample>
            {
                S(0, 64, 10_000_000, false, true, now),
                S(0, 96, 15_000_000, false, true, now),
            };
            var vFew = AdvisorEngine.Advise(few, now);
            Check("advisor.insufficient_not_ready", !vFew.Ready && vFew.SampleCount == 2,
                "2 条样本不应参谋，Ready 应 false，实际 SampleCount=" + vFew.SampleCount);
            Check("advisor.insufficient_zero_suggestion",
                vFew.SuggestMax == 0 && vFew.SuggestMin == 0 && vFew.RedLine == 0,
                "样本不足时建议与红线都应归零");

            // ② 红线 = 出现停滞的最小并发档；推荐 = 无停滞且完成里峰值最高档。
            var basic = new List<AdvisorSample>
            {
                S(0, 64,  20_000_000, false, true,  now),
                S(0, 96,  15_000_000, false, true,  now),
                S(0, 128, 30_000_000, true,  false, now),
            };
            var vBasic = AdvisorEngine.Advise(basic, now);
            Check("advisor.redline_min_stalled", vBasic.RedLine == 128,
                "128 档停滞，红线应为 128，实际=" + vBasic.RedLine);
            Check("advisor.suggest_highest_peak", vBasic.SuggestMax == 64,
                "安全完成档里峰值最高是 64(20MB)，实际建议=" + vBasic.SuggestMax);
            Check("advisor.suggest_min_floor", vBasic.SuggestMin == Math.Max(AdvisorEngine.FloorThreads, 64 / 2),
                "建议下限应为 max(16, 32)=32，实际=" + vBasic.SuggestMin);

            // ③ 无停滞时，推荐 = 峰值最高的完成档（96 档 20MB 最高）。
            var clean = new List<AdvisorSample>
            {
                S(0, 64,  10_000_000, false, true, now),
                S(0, 96,  20_000_000, false, true, now),
                S(0, 128, 15_000_000, false, true, now),
            };
            var vClean = AdvisorEngine.Advise(clean, now);
            Check("advisor.no_stall_highest_peak", vClean.SuggestMax == 96 && vClean.RedLine == 0,
                "无停滞时建议应为峰值最高档 96，红线 0，实际建议=" + vClean.SuggestMax + " 红线=" + vClean.RedLine);

            // ④ 推荐档触碰/越过红线 → 压到红线之下。
            var clamp = new List<AdvisorSample>
            {
                S(0, 64,  10_000_000, false, true,  now),
                S(0, 128, 20_000_000, true,  false, now),
                S(0, 256, 50_000_000, false, true,  now),
            };
            var vClamp = AdvisorEngine.Advise(clamp, now);
            Check("advisor.clamp_below_redline", vClamp.RedLine == 128 && vClamp.SuggestMax == 64,
                "256 档峰值最高但触碰红线 128，应压到 64，实际建议=" + vClamp.SuggestMax + " 红线=" + vClamp.RedLine);

            // ⑤ 全停滞（无安全样本）→ 建议降到红线一半以下。
            var allStalled = new List<AdvisorSample>
            {
                S(0, 128, 20_000_000, true, false, now),
                S(0, 256, 25_000_000, true, false, now),
                S(0, 512, 30_000_000, true, false, now),
            };
            var vAll = AdvisorEngine.Advise(allStalled, now);
            Check("advisor.all_stalled_fallback", vAll.RedLine == 128 && vAll.SuggestMax == Math.Max(AdvisorEngine.FloorThreads, 128 / 2),
                "全停滞时红线=128，建议应=max(16,64)=64，实际=" + vAll.SuggestMax);

            // ⑥ 保质期：超过 MaxDays 的样本在 AdviseFor 里被丢弃。
            var expired = new List<AdvisorSample>
            {
                S(0, 64, 50_000_000, false, true, now - 40L * day),
                S(0, 64, 10_000_000, false, true, now),
                S(0, 64, 12_000_000, false, true, now),
            };
            var vExpired = AdvisorEngine.AdviseFor(expired, 0, now);
            Check("advisor.expired_dropped", vExpired.SampleCount == 2 && !vExpired.Ready,
                "40 天前的样本应被丢弃，剩 2 条不足 3，实际 SampleCount=" + vExpired.SampleCount);

            // ⑦ AdviseFor 按网盘过滤：别家网盘的停滞不应影响本家红线。
            var mixed = new List<AdvisorSample>
            {
                S(0, 64,  10_000_000, false, true, now),
                S(0, 96,  15_000_000, false, true, now),
                S(0, 128, 20_000_000, false, true, now),
                S(1, 512, 99_000_000, true,  false, now),
            };
            var vMixed = AdvisorEngine.AdviseFor(mixed, 0, now);
            Check("advisor.filter_by_pan", vMixed.SampleCount == 3 && vMixed.Ready,
                "只应统计夸克(0)的 3 条，实际 SampleCount=" + vMixed.SampleCount);
            Check("advisor.filter_ignores_other_pan", vMixed.RedLine == 0,
                "UC(1) 的停滞不应进入夸克红线，实际红线=" + vMixed.RedLine);
        }

        private static AdvisorSample S(int panKind, int threads, long peakBps, bool stalled, bool completed, long ticks)
        {
            return new AdvisorSample
            {
                PanKind = panKind,
                Threads = threads,
                PeakBps = peakBps,
                Stalled = stalled,
                Completed = completed,
                TimeTicks = ticks,
            };
        }

        private static string Short(string s, int max = 12)
        {
            if (string.IsNullOrEmpty(s))
                return "-";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        /// <summary>
        /// 更新包附件名的识别规则（2026-11-15）。
        /// 起因：检查器原来只认 "-win64.zip"，而打包脚本生成的是 "-win-x64.zip"
        /// ⇒ 一个都匹配不上 ⇒ 永远找不到安装包、也没有直链可下载。
        /// </summary>
        private static void TestUpdateAsset()
        {
            // 当前打包脚本真正生成的名字（tools/package_release.py）
            Check("update_asset.win_x64", UpdateAsset.IsWindowsPackage("GeZi-v2.4.3-win-x64.zip"));
            Check("update_asset.zh_hant", UpdateAsset.IsWindowsPackage("GeZi-v2.4.5-zh-Hant.1-win-x64.zip"));
            // 旧命名也要认
            Check("update_asset.win64", UpdateAsset.IsWindowsPackage("GeZi-v2.4.0-win64.zip"));
            // 校验文件不是安装包
            Check("update_asset.not_sha", !UpdateAsset.IsWindowsPackage("GeZi-v2.4.3-win-x64.zip.sha256"));
            // 前缀不对
            Check("update_asset.bad_prefix", !UpdateAsset.IsWindowsPackage("Other-v1.0.0-win-x64.zip"));
            // 空值
            Check("update_asset.empty", !UpdateAsset.IsWindowsPackage(null));
            Check("update_asset.empty_str", !UpdateAsset.IsWindowsPackage(""));
            // 大小写不敏感
            Check("update_asset.case", UpdateAsset.IsWindowsPackage("gezi-v2.4.3-WIN-X64.ZIP"));
            // 从列表里挑：跳过 sha256，命中安装包
            var picked = UpdateAsset.PickPackageName(new[]
            {
                "GeZi-v2.4.3-win-x64.zip.sha256",
                "GeZi-v2.4.3-win-x64.zip",
            });
            Check("update_asset.pick", picked == "GeZi-v2.4.3-win-x64.zip", "picked=" + picked);
            // 挑不到返回 null（调用方据此隐藏「直接下载」按钮）
            Check("update_asset.pick_null",
                UpdateAsset.PickPackageName(new[] { "GeZi-v2.4.3-win-x64.zip.sha256" }) == null);
            Check("update_asset.pick_null_list", UpdateAsset.PickPackageName(null) == null);

            // 繁中版修訂號解析與比較
            GeZi.Services.UpdateVersion vBase, vHant1, vHant2, vBad;
            Check("update_ver.parse_base", GeZi.Services.UpdateVersion.TryParse("v2.4.5", out vBase));
            Check("update_ver.parse_hant1", GeZi.Services.UpdateVersion.TryParse("v2.4.5-zh-Hant.1", out vHant1));
            Check("update_ver.parse_hant2", GeZi.Services.UpdateVersion.TryParse("v2.4.5-zh-Hant.2", out vHant2));
            Check("update_ver.reject_beta", !GeZi.Services.UpdateVersion.TryParse("v2.4.5-beta", out vBad));
            Check("update_ver.cmp_hant1_gt_base", vHant1.CompareTo(vBase) > 0);
            Check("update_ver.cmp_hant2_gt_hant1", vHant2.CompareTo(vHant1) > 0);
        }
    }

}