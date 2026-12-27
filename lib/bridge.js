// Node <-> native DeepDive host: NDJSON over stdio.
//   request  {"id":1,"cmd":"look","args":{...}}
//   response {"id":1,"ok":true,"result":{...}} | {"id":1,"ok":false,"error":{message,kind}}
//   event    {"event":"disarmed","reason":"hotkey|ttl","hotkey":"ctrl+alt+q"}
import { spawn } from "node:child_process";
import { hostExe } from "./pathing.js";

const DEFAULT_TIMEOUT_MS = 20000;
const STDERR_KEEP = 8192;

/** An error reported by — or about — the native host. `kind` is the host error kind. */
export class HostError extends Error {
  constructor(message, kind = "host_error") {
    super(message);
    this.name = "HostError";
    this.kind = typeof kind === "string" && kind ? kind : "host_error";
  }
}

export class HostBridge {
  /**
   * @param {{ exe?: string, requestTimeoutMs?: number }} [options]
   * `exe` is resolved lazily through pathing.hostExe() when omitted.
   */
  constructor({ exe, requestTimeoutMs = DEFAULT_TIMEOUT_MS } = {}) {
    this._exe = typeof exe === "string" && exe ? exe : null;
    this._timeoutMs =
      Number.isFinite(requestTimeoutMs) && requestTimeoutMs > 0 ? Number(requestTimeoutMs) : DEFAULT_TIMEOUT_MS;
    this._child = null;
    this._nextId = 1;
    this._pending = new Map(); // id -> { resolve, reject, timer, cmd }
    this._queue = Promise.resolve(); // one in-flight request at a time
    this._handlers = new Set();
    this._buffer = "";
    this._stderr = "";
    this._lastExit = null; // { code, signal }
  }

  /** True while the host process is up (spawned lazily by the first request). */
  get alive() {
    const child = this._child;
    return !!child && child.exitCode === null && !child.killed;
  }

  /** Tail of whatever the host printed on stdout as non-JSON (diagnostics only). */
  get stderrTail() {
    return this._stderr;
  }

  /** Last observed exit of the host process, or null. */
  get lastExit() {
    return this._lastExit;
  }

  /**
   * Subscribe to unsolicited host events (e.g. {event:"disarmed",reason:"hotkey"}).
   * @returns {() => void} unsubscribe
   */
  onEvent(handler) {
    if (typeof handler !== "function") throw new TypeError("onEvent(handler) needs a function");
    this._handlers.add(handler);
    return () => {
      this._handlers.delete(handler);
    };
  }

  /**
   * Send one request. Requests are serialized: the next one is only written to
   * the host after the previous one settled, so ids never interleave.
   * @param {string} cmd
   * @param {object} [args]
   * @param {{ timeoutMs?: number }} [options]
   * @returns {Promise<any>} the host `result`
   */
  request(cmd, args = {}, options = {}) {
    if (typeof cmd !== "string" || !cmd) {
      return Promise.reject(new HostError('request("cmd") needs a command name', "bad_request"));
    }
    const timeoutMs =
      Number.isFinite(options?.timeoutMs) && options.timeoutMs > 0 ? Number(options.timeoutMs) : this._timeoutMs;
    const run = () => this._send(cmd, args ?? {}, timeoutMs);
    const next = this._queue.then(run, run);
    // keep the chain fulfilled so a rejected request never poisons the queue
    this._queue = next.then(
      () => undefined,
      () => undefined,
    );
    return next;
  }

  /** Tear the host process down. The bridge can be used again (it respawns). */
  async close() {
    const child = this._child;
    this._child = null;
    this._buffer = "";
    this._failAll(new HostError("deepdive host bridge closed", "closed"));
    if (!child) return;
    try {
      if (child.stdin && !child.stdin.destroyed) {
        child.stdin.write(JSON.stringify({ id: 0, cmd: "quit", args: {} }) + "\n");
        child.stdin.end();
      }
    } catch {
      // the pipe is already gone; the kill below settles it
    }
    if (child.exitCode !== null) return;
    await new Promise((resolve) => {
      let timer = null;
      let done = false;
      const finish = () => {
        if (done) return;
        done = true;
        if (timer) clearTimeout(timer);
        resolve();
      };
      timer = setTimeout(() => {
        try {
          child.kill();
        } catch {
          // already gone
        }
        finish();
      }, 500);
      child.once("exit", finish);
      if (child.exitCode !== null) finish();
    });
  }

  // ---- internals ---------------------------------------------------------

  _ensureChild() {
    if (this.alive) return this._child;
    const exe = this._exe || hostExe();
    const child = spawn(exe, [], { stdio: ["pipe", "pipe", "pipe"], windowsHide: true });
    this._child = child;
    this._buffer = "";
    this._lastExit = null;

    child.stdout.setEncoding("utf8");
    child.stdout.on("data", (chunk) => this._onData(chunk));
    child.stderr.setEncoding("utf8");
    child.stderr.on("data", (chunk) => this._noteStderr(String(chunk)));
    // EPIPE when the host dies mid-write is reported through the exit handler.
    child.stdin.on("error", () => {});

    child.on("error", (err) => {
      const current = this._child === child;
      if (current) this._child = null;
      this._noteStderr(`spawn error: ${err?.message ?? err}\n`);
      if (current) this._failAll(new HostError(`cannot start the deepdive host: ${err?.message ?? err}`, "spawn_failed"));
    });

    child.on("exit", (code, signal) => {
      const current = this._child === child;
      if (current) this._child = null;
      this._lastExit = { code, signal };
      if (this._buffer.trim()) {
        this._noteStderr(this._buffer.trimEnd() + "\n");
        this._buffer = "";
      }
      if (current) {
        this._failAll(
          new HostError(`deepdive host exited (code=${code}${signal ? `, signal=${signal}` : ""})`, "host_exited"),
        );
      }
    });

    return child;
  }

  _send(cmd, args, timeoutMs) {
    return new Promise((resolve, reject) => {
      let child;
      try {
        child = this._ensureChild();
      } catch (err) {
        reject(err instanceof HostError ? err : new HostError(String(err?.message ?? err), "spawn_failed"));
        return;
      }
      const id = this._nextId++;
      const timer = setTimeout(() => {
        const pending = this._pending.get(id);
        if (!pending) return;
        this._pending.delete(id);
        reject(new HostError(`host request "${cmd}" timed out after ${timeoutMs} ms`, "timeout"));
      }, timeoutMs);
      if (typeof timer.unref === "function") timer.unref();
      this._pending.set(id, { resolve, reject, timer, cmd });

      let line;
      try {
        line = JSON.stringify({ id, cmd, args: args ?? {} }) + "\n";
      } catch (err) {
        clearTimeout(timer);
        this._pending.delete(id);
        reject(new HostError(`request args for "${cmd}" are not JSON-serializable: ${err?.message ?? err}`, "bad_request"));
        return;
      }
      try {
        child.stdin.write(line);
      } catch (err) {
        clearTimeout(timer);
        this._pending.delete(id);
        reject(new HostError(`cannot write to the deepdive host: ${err?.message ?? err}`, "write_failed"));
      }
    });
  }

  _onData(chunk) {
    this._buffer += chunk;
    let index;
    while ((index = this._buffer.indexOf("\n")) >= 0) {
      const line = this._buffer.slice(0, index);
      this._buffer = this._buffer.slice(index + 1);
      this._onLine(line);
    }
    // A host that never emits a newline must not grow this buffer without bound.
    if (this._buffer.length > 8 * 1024 * 1024) {
      this._noteStderr(this._buffer);
      this._buffer = "";
    }
  }

  _onLine(line) {
    const text = String(line).replace(/\r$/, "").trim();
    if (!text) return;
    let msg;
    try {
      msg = JSON.parse(text);
    } catch {
      this._noteStderr(text + "\n");
      return;
    }
    if (!msg || typeof msg !== "object" || Array.isArray(msg)) {
      this._noteStderr(text + "\n");
      return;
    }
    const has = (key) => Object.prototype.hasOwnProperty.call(msg, key);

    if (has("id") && (has("ok") || has("error"))) {
      const pending = this._pending.get(msg.id);
      if (!pending) return; // response to a request that already timed out (or to close()'s quit)
      this._pending.delete(msg.id);
      clearTimeout(pending.timer);
      if (msg.ok === true) {
        pending.resolve(msg.result ?? null);
        return;
      }
      const kind = typeof msg.error?.kind === "string" && msg.error.kind ? msg.error.kind : "host_error";
      const message =
        typeof msg.error?.message === "string" && msg.error.message
          ? msg.error.message
          : `host rejected "${pending.cmd}"`;
      pending.reject(new HostError(message, kind));
      return;
    }

    if (typeof msg.event === "string") {
      for (const handler of [...this._handlers]) {
        try {
          handler(msg);
        } catch (err) {
          this._noteStderr(`event handler failed: ${err?.message ?? err}\n`);
        }
      }
      return;
    }

    this._noteStderr(text + "\n");
  }

  _noteStderr(text) {
    this._stderr = (this._stderr + text).slice(-STDERR_KEEP);
    if (process.env.DEEPDIVE_HOST_LOG === "0") return;
    try {
      process.stderr.write(`[deepdive host] ${text}`);
    } catch {
      // stderr closed: the in-memory tail still has it
    }
  }

  _failAll(error) {
    const pending = [...this._pending.values()];
    this._pending.clear();
    for (const item of pending) {
      clearTimeout(item.timer);
      item.reject(error);
    }
  }
}
