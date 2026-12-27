// Arm / TTL bookkeeping. Pure: no I/O, no timers — expiry is computed on read,
// so nothing keeps the process alive.
export class Guard {
  /**
   * @param {{ ttlMs?: number }} [options] default arming lifetime (the host clamps to 1 s..1 h)
   */
  constructor({ ttlMs = 120000 } = {}) {
    this.ttlMs = Number.isFinite(ttlMs) && ttlMs > 0 ? Number(ttlMs) : 120000;
    this._until = 0;
  }

  /** True while the arming window is still open. */
  get armed() {
    return Date.now() < this._until;
  }

  /** Arm for `ttlMs` (defaults to the configured TTL). Returns the new armed state. */
  arm(ttlMs = this.ttlMs) {
    const ttl = Number.isFinite(ttlMs) && ttlMs > 0 ? Number(ttlMs) : this.ttlMs;
    this._until = Date.now() + ttl;
    return this.armed;
  }

  /** Drop arming immediately. */
  disarm() {
    this._until = 0;
  }

  /** Milliseconds left in the arming window (0 when disarmed). */
  remainingMs(now = Date.now()) {
    const left = this._until - now;
    return left > 0 ? left : 0;
  }

  /**
   * Apply an unsolicited host event. {event:"disarmed", reason} disarms us.
   * @returns {boolean} true when the event changed the state
   */
  applyHostEvent(event) {
    if (!event || typeof event !== "object") return false;
    const name = event.event ?? event.type;
    if (name === "disarmed") {
      this.disarm();
      return true;
    }
    return false;
  }
}
