// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Globalization;

namespace XEngine.Editor.Build.Web;

/// <summary>
/// Generates the clean-room download scheduler and <c>USER_DATA_PATH</c> LRU disk cache manager
/// (<c>xengine-cache-manager.js</c>) for mini-game containers:
/// <list type="bullet">
///   <item>Persistent <c>cache-index.json</c> with 150 MiB default quota, automatic LRU eviction,
///         storage-full recovery, stale-hash sweeping, and debounced index flushes.</item>
///   <item>In-flight URL request deduplication, priority scheduling (<c>boot/scene &gt; bundle &gt; default &gt; preload</c>),
///         per-frame request rate cap (<c>maxRequestsPerFrame</c>), concurrency limiting, and retry backoff.</item>
///   <item>Directory-level hash paths (<c>&lt;hash&gt;/&lt;basename&gt;.ttf</c>) so container <c>loadFont</c>
///         APIs never reject multi-dot font filenames.</item>
/// </list>
/// </summary>
internal static class MiniGameCacheAndDownloaderTemplate
{
    internal const string CacheManagerRelativePath = "xengine-cache-manager.js";
    internal const long DefaultMaxLocalCacheBytes = 150L * 1024 * 1024;

    internal static string CreateCacheManagerJs(long maxLocalCacheBytes = DefaultMaxLocalCacheBytes)
    {
        long effectiveMaxBytes = maxLocalCacheBytes > 0 ? maxLocalCacheBytes : DefaultMaxLocalCacheBytes;
        string maxBytesLiteral = effectiveMaxBytes.ToString(CultureInfo.InvariantCulture);

        return $$"""
            // XEngine mini-game download scheduler & USER_DATA_PATH LRU disk cache manager.
            // Platform-agnostic clean-room module: all filesystem/network I/O routes through pal.

            const INDEX_VERSION = 1;
            const DEFAULT_MAX_CACHE_BYTES = {{maxBytesLiteral}};
            const DEFAULT_TRIM_RATIO = 0.75;
            const DEFAULT_FLUSH_INTERVAL_MS = 500;
            const DEFAULT_DELETE_INTERVAL_MS = 50;
            const DEFAULT_MAX_REQUESTS_PER_FRAME = 6;
            const FONT_EXTENSIONS = { '.ttf': true, '.otf': true, '.woff': true, '.woff2': true };

            function sanitizeSegment(str) {
              return String(str || '').replace(/[^A-Za-z0-9._-]/g, '_');
            }

            function sanitizeSingleDotName(fileName) {
              const clean = sanitizeSegment(fileName || 'file');
              const lastDot = clean.lastIndexOf('.');
              if (lastDot <= 0)
                return clean.replace(/\./g, '_');
              const stem = clean.slice(0, lastDot).replace(/\./g, '_');
              const ext = clean.slice(lastDot).toLowerCase();
              return (stem || 'asset') + ext;
            }

            function parseCacheDescriptor(cacheKey, url) {
              const rawKey = String(cacheKey || '');
              let priority = 0;
              let keyBody = rawKey;
              const prioMatch = /^p(-?\d+)\|(.+)$/.exec(rawKey);
              if (prioMatch) {
                priority = parseInt(prioMatch[1], 10) || 0;
                keyBody = prioMatch[2];
              }
              let logicalPath = keyBody;
              let hash = '';
              const atIdx = keyBody.lastIndexOf('@');
              if (atIdx > 0 && atIdx < keyBody.length - 1) {
                logicalPath = keyBody.slice(0, atIdx);
                hash = keyBody.slice(atIdx + 1);
              }
              if (!logicalPath && url) {
                logicalPath = String(url).replace(/^[a-zA-Z]+:\/\/[^/]+\//, '').replace(/[?#].*$/, '');
              }
              return {
                cacheKey: keyBody || sanitizeSegment(url),
                logicalPath: logicalPath || keyBody,
                hash: hash,
                priority: priority
              };
            }

            function buildCacheFilePath(cacheRoot, cacheKey, logicalPath, hash) {
              if (!cacheRoot)
                return '';
              const lp = String(logicalPath || cacheKey || '').replace(/\\/g, '/');
              const baseName = lp.split('/').pop() || 'asset';
              const dot = baseName.lastIndexOf('.');
              const ext = dot >= 0 ? baseName.slice(dot).toLowerCase() : '';
              const isFont = !!FONT_EXTENSIONS[ext];
              if (isFont || hash) {
                const dirHash = sanitizeSegment(hash || sanitizeSegment(cacheKey).slice(0, 24) || 'v0');
                const safeBase = isFont ? sanitizeSingleDotName(baseName) : sanitizeSegment(baseName);
                return cacheRoot + '/' + dirHash + '/' + safeBase;
              }
              return cacheRoot + '/' + sanitizeSegment(cacheKey);
            }

            function isStorageFullError(err) {
              if (!err) return false;
              const msg = String(err.errMsg || err.message || err).toLowerCase();
              return msg.indexOf('maximum size') >= 0
                || msg.indexOf('limit is exceeded') >= 0
                || msg.indexOf('enospc') >= 0
                || msg.indexOf('no space') >= 0
                || msg.indexOf('storage full') >= 0;
            }

            function createManager(pal, options) {
              const P = pal || globalThis.__xenginePal;
              const opts = options || {};
              const userDataRoot = (P && P.userDataPath) ? String(P.userDataPath).replace(/[\\/]+$/, '') : '';
              const cacheRoot = userDataRoot ? (userDataRoot + '/xengine-cache') : '';
              const indexPath = cacheRoot ? (cacheRoot + '/cache-index.json') : '';
              const maxCacheBytes = (typeof opts.maxCacheBytes === 'number' && opts.maxCacheBytes > 0)
                ? opts.maxCacheBytes
                : DEFAULT_MAX_CACHE_BYTES;
              const trimRatio = (typeof opts.trimRatio === 'number' && opts.trimRatio > 0 && opts.trimRatio < 1)
                ? opts.trimRatio
                : DEFAULT_TRIM_RATIO;
              const flushIntervalMs = typeof opts.flushIntervalMs === 'number' ? opts.flushIntervalMs : DEFAULT_FLUSH_INTERVAL_MS;
              const deleteIntervalMs = typeof opts.deleteIntervalMs === 'number' ? opts.deleteIntervalMs : DEFAULT_DELETE_INTERVAL_MS;
              const maxConcurrency = Math.max(1, (opts.maxConcurrency || (P && P.maxCdnConcurrency) || 6) | 0);
              const maxRequestsPerFrame = Math.max(1, (opts.maxRequestsPerFrame || DEFAULT_MAX_REQUESTS_PER_FRAME) | 0);

              let index = { version: INDEX_VERSION, totalBytes: 0, entries: {} };
              let indexDirty = false;
              let flushTimer = null;
              let deleteTimer = null;
              const pendingDeleteFiles = [];
              const stats = {
                evictedCount: 0,
                staleSweptCount: 0,
                dedupHits: 0,
                cacheHits: 0,
                cacheMisses: 0
              };

              function ensureDir(dirPath) {
                if (!dirPath || !P) return false;
                if (P.fileExists(dirPath)) return true;
                try { P.mkdirSync(dirPath, true); return true; } catch (_) { return false; }
              }

              function parentDirOf(filePath) {
                const idx = filePath.lastIndexOf('/');
                return idx > 0 ? filePath.slice(0, idx) : '';
              }

              function recomputeTotalBytes() {
                let total = 0;
                for (const k in index.entries) {
                  const e = index.entries[k];
                  if (e && typeof e.bytes === 'number' && e.bytes > 0)
                    total += e.bytes;
                }
                index.totalBytes = total;
              }

              function loadIndexSync() {
                if (!indexPath || !P || !P.fileExists(indexPath))
                  return;
                try {
                  const raw = P.readFileSync(indexPath, 'utf8');
                  const text = typeof raw === 'string' ? raw : new TextDecoder('utf-8').decode(raw);
                  const parsed = JSON.parse(text);
                  if (parsed && parsed.entries && typeof parsed.entries === 'object') {
                    index = {
                      version: INDEX_VERSION,
                      totalBytes: 0,
                      entries: parsed.entries
                    };
                    recomputeTotalBytes();
                  }
                } catch (_) {
                  index = { version: INDEX_VERSION, totalBytes: 0, entries: {} };
                }
              }

              function flushIndexSync() {
                if (flushTimer) {
                  clearTimeout(flushTimer);
                  flushTimer = null;
                }
                if (!indexDirty || !indexPath || !P)
                  return false;
                if (!ensureDir(cacheRoot))
                  return false;
                try {
                  recomputeTotalBytes();
                  if (typeof P.writeFileSync === 'function') {
                    P.writeFileSync(indexPath, JSON.stringify(index), 'utf8');
                    indexDirty = false;
                    return true;
                  }
                } catch (_) { /* ignore flush failure */ }
                return false;
              }

              function scheduleIndexFlush() {
                indexDirty = true;
                if (flushTimer) return;
                if (flushIntervalMs <= 0) {
                  flushIndexSync();
                  return;
                }
                flushTimer = setTimeout(function () {
                  flushTimer = null;
                  flushIndexSync();
                }, flushIntervalMs);
              }

              function unlinkSafe(filePath) {
                if (!filePath || !P) return;
                try {
                  if (typeof P.unlinkSync === 'function')
                    P.unlinkSync(filePath);
                } catch (_) { /* already absent */ }
              }

              function pumpDeleteQueue() {
                if (pendingDeleteFiles.length === 0) {
                  deleteTimer = null;
                  return;
                }
                const next = pendingDeleteFiles.shift();
                unlinkSafe(next);
                if (pendingDeleteFiles.length > 0) {
                  deleteTimer = setTimeout(pumpDeleteQueue, Math.max(1, deleteIntervalMs));
                } else {
                  deleteTimer = null;
                }
              }

              function scheduleDelete(filePath, immediate) {
                if (!filePath) return;
                if (immediate || deleteIntervalMs <= 0) {
                  unlinkSafe(filePath);
                  return;
                }
                pendingDeleteFiles.push(filePath);
                if (!deleteTimer)
                  deleteTimer = setTimeout(pumpDeleteQueue, deleteIntervalMs);
              }

              function flushPendingDeletesSync() {
                if (deleteTimer) {
                  clearTimeout(deleteTimer);
                  deleteTimer = null;
                }
                while (pendingDeleteFiles.length > 0)
                  unlinkSafe(pendingDeleteFiles.shift());
              }

              function measureFileBytes(filePath) {
                if (!filePath || !P) return 0;
                if (typeof P.statSync === 'function') {
                  try {
                    const st = P.statSync(filePath);
                    if (st && typeof st.size === 'number')
                      return st.size;
                  } catch (_) { /* fallback below */ }
                }
                try {
                  const data = P.readFileSync(filePath);
                  return data && typeof data.byteLength === 'number' ? data.byteLength : 0;
                } catch (_) {
                  return 0;
                }
              }

              function sweepStaleVersions(logicalPath, currentHash, keepFile, immediate) {
                if (!logicalPath) return 0;
                let swept = 0;
                const keys = Object.keys(index.entries);
                for (let i = 0; i < keys.length; i++) {
                  const k = keys[i];
                  const entry = index.entries[k];
                  if (!entry) continue;
                  const sameLogical = entry.logicalPath === logicalPath;
                  const hashChanged = currentHash && entry.hash && entry.hash !== currentHash;
                  const pathChanged = keepFile && entry.file && entry.file !== keepFile;
                  if (sameLogical && (hashChanged || pathChanged)) {
                    const oldFile = entry.file;
                    index.totalBytes = Math.max(0, index.totalBytes - (entry.bytes || 0));
                    delete index.entries[k];
                    stats.staleSweptCount++;
                    swept++;
                    if (oldFile && oldFile !== keepFile)
                      scheduleDelete(oldFile, immediate);
                  }
                }
                if (swept > 0)
                  scheduleIndexFlush();
                return swept;
              }

              function clearLRU(targetFreeBytes, lruOptions) {
                const immediate = !!(lruOptions && lruOptions.immediate);
                const requestedFree = Math.max(0, Number(targetFreeBytes) || 0);
                const goalBytes = requestedFree > 0
                  ? Math.max(0, maxCacheBytes - requestedFree)
                  : Math.floor(maxCacheBytes * trimRatio);

                recomputeTotalBytes();
                if (index.totalBytes <= goalBytes)
                  return 0;

                const list = [];
                for (const k in index.entries) {
                  const e = index.entries[k];
                  if (e) list.push({ key: k, entry: e });
                }
                list.sort(function (a, b) {
                  return (a.entry.lastTime || 0) - (b.entry.lastTime || 0);
                });

                let removed = 0;
                for (let i = 0; i < list.length && index.totalBytes > goalBytes; i++) {
                  const item = list[i];
                  const file = item.entry.file;
                  const sz = item.entry.bytes || 0;
                  delete index.entries[item.key];
                  index.totalBytes = Math.max(0, index.totalBytes - sz);
                  stats.evictedCount++;
                  removed++;
                  scheduleDelete(file, immediate);
                }

                if (removed > 0) {
                  if (immediate) flushIndexSync();
                  else scheduleIndexFlush();
                }
                return removed;
              }

              function getCachedPath(cacheKey, url) {
                const desc = parseCacheDescriptor(cacheKey, url);
                const entry = index.entries[desc.cacheKey];
                if (entry && entry.file && P && P.fileExists(entry.file)) {
                  entry.lastTime = Date.now();
                  stats.cacheHits++;
                  scheduleIndexFlush();
                  return entry.file;
                }
                if (entry) {
                  index.totalBytes = Math.max(0, index.totalBytes - (entry.bytes || 0));
                  delete index.entries[desc.cacheKey];
                  scheduleIndexFlush();
                }
                // Legacy flat file fallback if present before index existed
                if (cacheRoot && desc.cacheKey) {
                  const candidate = buildCacheFilePath(cacheRoot, desc.cacheKey, desc.logicalPath, desc.hash);
                  if (candidate && P && P.fileExists(candidate)) {
                    const bytes = measureFileBytes(candidate);
                    index.entries[desc.cacheKey] = {
                      file: candidate,
                      logicalPath: desc.logicalPath,
                      hash: desc.hash,
                      bytes: bytes,
                      lastTime: Date.now()
                    };
                    recomputeTotalBytes();
                    stats.cacheHits++;
                    scheduleIndexFlush();
                    return candidate;
                  }
                }
                stats.cacheMisses++;
                return '';
              }

              function storeTempFile(tempPath, cacheKey, url, storeOptions) {
                if (!tempPath) return '';
                if (!cacheRoot || !cacheKey) return tempPath;
                const immediate = !!(storeOptions && storeOptions.immediate);
                const desc = parseCacheDescriptor(cacheKey, url);
                const destPath = buildCacheFilePath(cacheRoot, desc.cacheKey, desc.logicalPath, desc.hash);
                const incomingBytes = (storeOptions && typeof storeOptions.bytes === 'number')
                  ? storeOptions.bytes
                  : measureFileBytes(tempPath);

                sweepStaleVersions(desc.logicalPath, desc.hash, destPath, immediate);

                if (index.totalBytes + incomingBytes > maxCacheBytes) {
                  const neededFree = Math.max(incomingBytes, Math.ceil(maxCacheBytes * (1 - trimRatio)));
                  clearLRU(neededFree, { immediate: true });
                }

                const parent = parentDirOf(destPath);
                if (!ensureDir(parent || cacheRoot))
                  return tempPath;

                function copyIntoCache() {
                  P.copyFileSync(tempPath, destPath);
                  const recordedBytes = incomingBytes > 0 ? incomingBytes : measureFileBytes(destPath);
                  const prev = index.entries[desc.cacheKey];
                  if (prev)
                    index.totalBytes = Math.max(0, index.totalBytes - (prev.bytes || 0));
                  index.entries[desc.cacheKey] = {
                    file: destPath,
                    logicalPath: desc.logicalPath,
                    hash: desc.hash,
                    bytes: recordedBytes,
                    lastTime: Date.now()
                  };
                  recomputeTotalBytes();
                  if (immediate) flushIndexSync();
                  else scheduleIndexFlush();
                  return destPath;
                }

                try {
                  return copyIntoCache();
                } catch (err) {
                  if (isStorageFullError(err)) {
                    clearLRU(Math.max(incomingBytes * 2, Math.ceil(maxCacheBytes * 0.5)), { immediate: true });
                    try {
                      return copyIntoCache();
                    } catch (_) {
                      return tempPath;
                    }
                  }
                  return tempPath;
                }
              }

              function clearAll() {
                flushPendingDeletesSync();
                if (flushTimer) {
                  clearTimeout(flushTimer);
                  flushTimer = null;
                }
                index = { version: INDEX_VERSION, totalBytes: 0, entries: {} };
                indexDirty = false;
                if (!cacheRoot || !P) return false;
                try { P.rmdirSync(cacheRoot, true); return true; } catch (_) { return false; }
              }

              // Priority + per-frame paced + in-flight URL deduplicating download queue.
              let activeDownloads = 0;
              let startedThisFrame = 0;
              let frameResetScheduled = false;
              const pendingQueue = [];
              const inFlightByUrl = {};

              function scheduleFrameBudgetReset() {
                if (frameResetScheduled) return;
                frameResetScheduled = true;
                setTimeout(function () {
                  frameResetScheduled = false;
                  startedThisFrame = 0;
                  drainQueue();
                }, 0);
              }

              function sortPendingQueue() {
                pendingQueue.sort(function (a, b) {
                  if (b.priority !== a.priority) return b.priority - a.priority;
                  return a.seq - b.seq;
                });
              }

              function startAttempt(job, attempt) {
                P.downloadFile(job.url).then(function (tempPath) {
                  activeDownloads--;
                  delete inFlightByUrl[job.url];
                  drainQueue();
                  for (let i = 0; i < job.waiters.length; i++)
                    job.waiters[i].resolve(tempPath);
                }).catch(function (err) {
                  const code = err && typeof err.statusCode === 'number' ? err.statusCode : 0;
                  if (attempt < 2 && (code === 0 || code >= 500)) {
                    setTimeout(function () { startAttempt(job, attempt + 1); }, 250 * (attempt + 1));
                    return;
                  }
                  activeDownloads--;
                  delete inFlightByUrl[job.url];
                  drainQueue();
                  const failure = err || { statusCode: 0 };
                  for (let i = 0; i < job.waiters.length; i++)
                    job.waiters[i].reject(failure);
                });
              }

              function drainQueue() {
                if (pendingQueue.length === 0) return;
                sortPendingQueue();
                while (activeDownloads < maxConcurrency && startedThisFrame < maxRequestsPerFrame && pendingQueue.length > 0) {
                  const job = pendingQueue.shift();
                  job.started = true;
                  activeDownloads++;
                  startedThisFrame++;
                  startAttempt(job, 0);
                }
                if (pendingQueue.length > 0 && startedThisFrame >= maxRequestsPerFrame)
                  scheduleFrameBudgetReset();
              }

              let jobSeq = 0;
              function enqueueDownload(url, priority) {
                const prio = typeof priority === 'number' ? priority : 0;
                const existing = inFlightByUrl[url];
                if (existing) {
                  stats.dedupHits++;
                  if (!existing.started && prio > existing.priority)
                    existing.priority = prio;
                  return new Promise(function (resolve, reject) {
                    existing.waiters.push({ resolve: resolve, reject: reject });
                  });
                }
                return new Promise(function (resolve, reject) {
                  const job = {
                    url: url,
                    priority: prio,
                    seq: ++jobSeq,
                    started: false,
                    waiters: [{ resolve: resolve, reject: reject }]
                  };
                  inFlightByUrl[url] = job;
                  pendingQueue.push(job);
                  drainQueue();
                });
              }

              function downloadWithCache(url, cacheKey, dlOptions) {
                const desc = parseCacheDescriptor(cacheKey, url);
                const priority = (dlOptions && typeof dlOptions.priority === 'number')
                  ? dlOptions.priority
                  : desc.priority;
                const hit = cacheKey ? getCachedPath(cacheKey, url) : '';
                if (hit)
                  return Promise.resolve({ filePath: hit, fromCache: true });
                return enqueueDownload(url, priority).then(function (tempPath) {
                  const stored = cacheKey ? storeTempFile(tempPath, cacheKey, url, dlOptions) : tempPath;
                  return { filePath: stored || tempPath, fromCache: false };
                });
              }

              function getStats() {
                recomputeTotalBytes();
                return {
                  totalBytes: index.totalBytes,
                  maxCacheBytes: maxCacheBytes,
                  entryCount: Object.keys(index.entries).length,
                  evictedCount: stats.evictedCount,
                  staleSweptCount: stats.staleSweptCount,
                  dedupHits: stats.dedupHits,
                  cacheHits: stats.cacheHits,
                  cacheMisses: stats.cacheMisses,
                  activeDownloads: activeDownloads,
                  queuedDownloads: pendingQueue.length
                };
              }

              loadIndexSync();

              return {
                cacheRoot: cacheRoot,
                indexPath: indexPath,
                maxCacheBytes: maxCacheBytes,
                buildCacheFilePath: function (key, logicalPath, hash) {
                  return buildCacheFilePath(cacheRoot, key, logicalPath, hash);
                },
                parseCacheDescriptor: parseCacheDescriptor,
                getCachedPath: getCachedPath,
                storeTempFile: storeTempFile,
                sweepStaleVersions: sweepStaleVersions,
                clearLRU: clearLRU,
                clearAll: clearAll,
                flushIndexSync: flushIndexSync,
                flushPendingDeletesSync: flushPendingDeletesSync,
                enqueueDownload: enqueueDownload,
                downloadWithCache: downloadWithCache,
                getActiveDownloadCount: function () { return activeDownloads; },
                getStats: getStats
              };
            }

            module.exports = {
              createManager: createManager,
              buildCacheFilePath: buildCacheFilePath,
              parseCacheDescriptor: parseCacheDescriptor,
              sanitizeSingleDotName: sanitizeSingleDotName,
              DEFAULT_MAX_CACHE_BYTES: DEFAULT_MAX_CACHE_BYTES
            };
            """;
    }
}
