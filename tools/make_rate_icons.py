"""Writes the status bar's rate icons: src/MS43Logger.Android/Resources/drawable/ic_rate_00.xml .. ic_rate_99.xml and
ic_rate_dash.xml, two seven-segment digits in a 24 dp square.

They are resources, not drawn bitmaps, because some head units' status bars (FYT among them) read only a
notification's resource icon and show the app's own icon for anything else. Run again only to change their look:
python tools/make_rate_icons.py
"""
import os

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, '..', 'src', 'MS43Logger.Android', 'Resources', 'drawable')

TOP, HEIGHT, WIDTH, THICK = 3.0, 18.0, 9.0, 2.4
SEGMENTS = {
    0: 'abcdef', 1: 'bc', 2: 'abged', 3: 'abgcd', 4: 'fgbc', 5: 'afgcd', 6: 'afgedc', 7: 'abc', 8: 'abcdefg', 9: 'abcdfg',
}


def rect(x, y, w, h):
    return f'M{x:.2f},{y:.2f}h{w:.2f}v{h:.2f}h{-w:.2f}z'


def segment(name, x):
    half = HEIGHT / 2
    mid = TOP + half
    return {
        'a': rect(x, TOP, WIDTH, THICK),
        'b': rect(x + WIDTH - THICK, TOP, THICK, half + THICK / 2),
        'c': rect(x + WIDTH - THICK, mid - THICK / 2, THICK, half + THICK / 2),
        'd': rect(x, TOP + HEIGHT - THICK, WIDTH, THICK),
        'e': rect(x, mid - THICK / 2, THICK, half + THICK / 2),
        'f': rect(x, TOP, THICK, half + THICK / 2),
        'g': rect(x, mid - THICK / 2, WIDTH, THICK),
    }[name]


def digit(value, x):
    return ''.join(segment(name, x) for name in SEGMENTS[value])


def vector(path, comment):
    return f'''<?xml version="1.0" encoding="utf-8"?>
<!-- {comment} Written by tools/make_rate_icons.py. -->
<vector xmlns:android="http://schemas.android.com/apk/res/android"
    android:width="24dp" android:height="24dp" android:viewportWidth="24" android:viewportHeight="24">
  <path android:fillColor="#FFFFFFFF" android:pathData="{path}" />
</vector>
'''


def main():
    for n in range(100):
        path = digit(n, 7.5) if n < 10 else digit(n // 10, 2.0) + digit(n % 10, 13.0)
        with open(os.path.join(OUT, f'ic_rate_{n:02d}.xml'), 'w', encoding='utf-8', newline='\n') as f:
            f.write(vector(path, f'The status bar icon for {n} samples a second.'))
    dash = segment('g', 2.0) + segment('g', 13.0)
    with open(os.path.join(OUT, 'ic_rate_dash.xml'), 'w', encoding='utf-8', newline='\n') as f:
        f.write(vector(dash, 'The status bar icon while the link reconnects.'))


if __name__ == '__main__':
    main()
