"""Check a first-slot join loss independently of the explicit gap-request test.

The relay drops one UDP fragment and the target revision's ACKs. A silent
receiver may get the initial probe before it is able to send a gap request.
Require evidence of completed delivery and progress to a new revision, and
reject retries of intact slots, even when a bulk replay completes quickly.
"""
import re
import sys
from pathlib import Path


def inspect(path):
    events = []
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        match = re.match(r"(\d+)ms (.*)", line)
        if match:
            events.append((int(match[1]), match[2]))

    def first(pattern, after=0):
        for i, (ms, detail) in enumerate(events[after:], after):
            match = re.fullmatch(pattern, detail)
            if match:
                return i, ms, match
        raise ValueError("missing event: " + pattern)

    target, _, fields = first(r"target revision=(\d+) fragment=(\d+) logicalChunks=(\d+)")
    rev, frag, size = map(int, fields.groups())
    if size < 2 or not target or not re.fullmatch(
        rf"source revision={rev} slot=0 first=True armed=\w+ fragment={frag}", events[target-1][1]
    ):
        raise ValueError("not an initial multi-chunk first-slot loss")
    dropped, start, _ = first(rf"drop revision={rev} fragment={frag} index=1", target)
    ack, ack_ms, _ = first(rf"drop ack revision={rev}", dropped)
    repeated, _, _ = first(rf"progress complete={rev} wanted={rev+1} slot=\d+", ack)
    end, next_ms, _ = first(rf"source revision={rev+1} slot=0 first=True .*", repeated)
    first_pass = {0}
    repairs = []
    requested = False
    for i in range(dropped+1, end):
        ms, text = events[i]
        if text == f"progress complete={rev-1} wanted={rev} slot=0" and not repairs:
            requested = True
        m = re.match(rf"source revision={rev} slot=(\d+) ", text)
        if not m:
            continue
        slot = int(m[1])
        if slot in first_pass:
            repairs.append((slot, ms-start, i))
        first_pass.add(slot)
    if first_pass != set(range(size)) or not repairs or repairs[0][2] >= ack:
        raise ValueError("incomplete initial send or no repair before ACK")
    slots = [r[0] for r in repairs]
    description = (f"chunks={size} mode={'requested' if requested else 'unsolicited'} "
                   f"retries={slots} first_ms={repairs[0][1]} after_ack_loss_ms={next_ms-ack_ms}")
    if any(slots) or repairs[0][1] >= 1000 or next_ms-ack_ms >= 1000:
        raise ValueError(description)
    return description


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit("Provide one or more relay loss trace files")
    failed = False
    for name in sys.argv[1:]:
        try:
            print("PASS", name, inspect(Path(name)))
        except ValueError as exc:
            failed = True
            print("FAIL", name, exc)
    sys.exit(int(failed))
