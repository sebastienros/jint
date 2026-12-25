// What the two engines share: one run at a time, and an end for a run that does not end by itself.
//
// A subclass has `backstopMs`, the time a run gets after its limit; start(), which resolves when the engine can take a
// run; post(message), which sends it one; and kill(), which ends whatever it is doing.
export class Host {
  nextId = 1;
  current = null;

  /**
   * Runs one request. onConsole receives { level, depth, text } as the code prints; the promise resolves with the
   * result ({ status, value, error, line, column, pending, durationMs }), never rejects.
   */
  run(request, timeoutMs, onConsole) {
    this.stop();
    return new Promise(resolve => {
      const run = this.current = { id: this.nextId++, onConsole, resolve, posted: false, backstop: undefined };
      this.start().then(() => {
        // While the engine was loading, this run was stopped or another one took its place.
        if (this.current !== run) {
          return;
        }
        run.posted = true;
        run.backstop = setTimeout(() => this.end({ status: "timeout", error: `The run did not stop within its time limit (${timeoutMs} ms) and its worker was terminated.` }), timeoutMs + this.backstopMs);
        this.post({ type: "run", id: run.id, request });
      }, error => {
        if (this.current === run) {
          this.finish({ status: "error", error: "The engine could not start: " + error.message });
        }
      });
    });
  }

  /** Ends the current run, if any. */
  stop() {
    if (this.current) {
      this.end({ status: "stopped", error: "The run was stopped." });
    }
  }

  end(result) {
    // An engine that is still loading goes on loading, for the next run.
    if (this.current.posted) {
      this.kill();
    }
    this.finish(result);
  }

  /** A message of the engine about the run with this id. */
  receive(data) {
    if (!this.current || data?.id !== this.current.id) {
      return;
    }
    if (data.type === "console") {
      this.current.onConsole({ level: String(data.level), depth: Number(data.depth) || 0, text: String(data.text) });
    } else if (data.type === "done") {
      this.finish(data.result ?? { status: "error", error: "No result." });
    }
  }

  finish(result) {
    const run = this.current;
    if (run) {
      this.current = null;
      clearTimeout(run.backstop);
      run.resolve(result);
    }
  }
}
