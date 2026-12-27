"""Read one managed/Metal log pair from the same launch. No device access."""
from collections import Counter, defaultdict
from datetime import datetime
from pathlib import Path
from statistics import median
import sys


def fields(line):
    return dict(item.rstrip('.').split('=', 1) for item in line.split() if '=' in item)


def summarize(managed, host):
    # Frame sequences restart at launch. Bound the managed start by the host's
    # launch and first managed image, whose UTC stamps only have whole seconds.
    def second(line):
        return datetime.fromisoformat(line.split()[0]).replace(microsecond=0)

    frame = next((line for line in host if ' First C# frame:' in line), None)
    if not frame or not second(host[0]) <= second(managed[0]) <= second(frame):
        raise ValueError('Expected logs from the same launch with a first frame.')
    shown = {}
    for line in host:
        if line.startswith('CombatShown '):
            data = fields(line)
            seq = int(data['sequence'])
            if seq in shown:
                raise ValueError(f'Duplicate Metal response for sequence {seq}')
            shown[seq] = int(data['pollToShownUs'])

    groups = defaultdict(list)
    rounds = 0
    for part in ('\n' + '\n'.join(managed)).split('\nCombatCadence ')[1:]:
        lines = part.splitlines()
        header = next((fields(s) for s in lines if s.startswith('CombatResponses ')), None)
        if not header:
            continue  # No manual trace in the benchmark or an unfinished fight.
        transfer = next((fields(s) for s in lines if s.startswith('CombatTransfer ')), None)
        mode = 'A'
        if fields(lines[0])['frameLocked'] == 'True':
            if not transfer:
                raise ValueError('Missing B transfer counters.')
            mode = {'True': 'B-test', 'False': 'B-control'}[transfer['onDemand']]
        rounds += 1
        rows = [fields(s) for s in lines if s.startswith('CombatResponse ')]
        if len(rows) != int(header['count']):
            raise ValueError('Incomplete managed response batch.')
        outcomes = Counter()
        for row in rows:
            outcome = row['outcome']
            if outcome != 'copied':
                outcomes[outcome] += 1
                continue
            seq = int(row['sequence'])
            if transfer and not int(transfer['first']) <= seq <= int(transfer['last']):
                raise ValueError('Acquisition outside its battle.')
            if seq not in shown or shown[seq] < 0:
                outcomes['missing' if seq not in shown else 'dropped'] += 1
                continue
            times = [int(row[key + 'Ms']) for key in ('input', 'routed', 'read', 'reaction', 'pose', 'publish')]
            total = int(row['pollMs']) - times[0] + shown[seq] / 1000
            if times != sorted(times) or total < times[-1] - times[0]:
                outcomes['invalidTime'] += 1
                continue
            outcomes['shown'] += 1
            groups[mode, row['device'], row['action']].append(
                (times[2] - times[0], times[3] - times[0], total))
        print(f"fight={rounds} {mode} overflow={header['overflow']} outcomes={dict(outcomes)}")
    if not rounds:
        print('No completed manual combat traces.')
    for key, values in sorted(groups.items()):
        read, reaction, display = zip(*values)
        print(*key, f'n={len(values)} medianReadMs={median(read):.1f} '
              f'medianReactionMs={median(reaction):.1f} medianShownMs={median(display):.1f} '
              f'maxShownMs={max(display):.1f}')


if __name__ == '__main__':
    if len(sys.argv) != 3:
        sys.exit('Usage: Read-Responses.py ios-session.log logs/host-…log')
    summarize(*(Path(name).read_text(encoding='utf-8').splitlines() for name in sys.argv[1:]))
