"""Fit packaged scenes and their coordinates to the host's frame budget."""
import json
from pathlib import Path
import subprocess
import sys


def fit_scene(path, ffmpeg, height):
    """Resample the staged background only. Atlas coordinates and animation clocks stay native."""
    scene = json.loads(path.read_text(encoding='utf-8-sig'))
    source_height = scene['height']
    if scene['width'] * 9 != source_height * 16:
        raise ValueError(f'Expected a 16:9 scene at {path}')
    if source_height <= height:
        return

    def scale(value):
        return (value * height + source_height // 2) // source_height

    def fit_rect(rect):
        for axis, extent in (('x', 'width'), ('y', 'height')):
            start = rect[axis]
            rect[axis] = scale(start)
            rect[extent] = scale(start + rect[extent]) - rect[axis]
            if rect[extent] <= 0:
                raise ValueError(f'Empty rectangle in {path}')

    def write(target, data):
        target.write_text(json.dumps(data, separators=(',', ':')) + '\n', encoding='utf-8')

    folder = path.parent
    background = folder / scene['background']
    if background.resolve().parent != folder or background.suffix.lower() != '.bmp':
        raise ValueError(f'Invalid staged background: {background}')
    width = scale(scene['width'])
    temporary = background.with_suffix('.resized.bmp')
    subprocess.run([ffmpeg, '-v', 'error', '-nostdin', '-y', '-i', background,
                    '-vf', f'scale={width}:{height}:flags=lanczos', '-pix_fmt', 'bgr24',
                    '-frames:v', '1', '-update', '1', temporary], check=True)
    temporary.replace(background)
    scene.update(width=width, height=height)
    for layer in scene['layers']:
        fit_rect(layer)
    write(path, scene)

    layout = folder / 'town-layout.json'
    if layout.exists():
        town = json.loads(layout.read_text(encoding='utf-8-sig'))
        for item in town['objects']:
            fit_rect(item)
            for label in ('labelX', 'labelY'):
                item[label] = scale(item[label])
        write(layout, town)

    mask = folder.parent / 'Water' / (folder.name + '.json')
    if mask.exists():
        water = json.loads(mask.read_text(encoding='utf-8-sig'))
        for reach in water['banks'] + water.get('falls', []):
            previous = -1
            for point in reach:
                point[:] = map(scale, point)
                if point[0] <= previous or point[1] >= point[2]:
                    raise ValueError(f'Degenerate section in {mask}')
                previous = point[0]
        for ring in water.get('rings', []):
            ring[:2] = map(scale, ring[:2])
        write(mask, water)
    print(f'{folder.name}: {width}x{height}')


if __name__ == '__main__':
    root = Path(sys.argv[1]).resolve(strict=True)
    masters = Path(__file__).resolve().parents[2] / 'Assets'
    if root.is_relative_to(masters) or int(sys.argv[3]) not in (1080, 1440):
        raise ValueError('Expected a staged artwork directory and host target height.')
    for manifest in root.glob('*/manifest.json'):
        fit_scene(manifest, sys.argv[2], int(sys.argv[3]))
