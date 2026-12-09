"""The Waveshare 2.9inch e-Paper Module (V2) (296 × 128, black/white), the supported fallback
display (P5-13).

The command sequence is Waveshare's reference driver for this module, rewritten to the box's
conventions: RaspberryPi_JetsonNano/python/lib/waveshare_epd/epd2in9_V2.py, V1.1 of 2022-08-09,
read at github.com/waveshareteam/e-Paper commit d28b3c4cfc78eef1c6cd6e6e3013654e449d2864 (MIT,
"Waveshare team"). Only the full refresh is taken — `init` with the WS_20_30 waveform table,
`display`, `sleep`; the partial, fast and four-grey modes are not used. The reference code does
not name the controller; the command numbers are the ones it comments (0x24 WRITE_RAM, 0x22
DISPLAY_UPDATE_CONTROL_2, 0x20 MASTER_ACTIVATION, 0x10 DEEP_SLEEP_MODE).

The panel's own orientation is upright, 128 wide and 296 high; the box draws it lying down, 296
wide, and `buffer` turns the picture a quarter turn the way the reference `getbuffer` does (a
pixel at x, y goes to y, 295 − x).

The interface every driver has: `size`, `init()`, `show(image)`, `sleep()`.
"""

from PIL import Image

from box_epd import send, turned

# The panel as its controller counts it.
NATIVE_WIDTH = 128
NATIVE_HEIGHT = 296

# The full refresh's waveform, WS_20_30 of the reference driver: 153 bytes of LUT, then the gate
# voltage end option (0x3F), the gate voltage (0x03), the three source voltages (0x04) and VCOM
# (0x2C).
WS_20_30 = (
    0x80, 0x66, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x00,
    0x10, 0x66, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00,
    0x80, 0x66, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x00,
    0x10, 0x66, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x20, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x14, 0x08, 0x00, 0x00, 0x00, 0x00, 0x02,
    0x0A, 0x0A, 0x00, 0x0A, 0x0A, 0x00, 0x01,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x14, 0x08, 0x00, 0x01, 0x00, 0x00, 0x01,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
    0x44, 0x44, 0x44, 0x44, 0x44, 0x44, 0x00, 0x00, 0x00,
    0x22, 0x17, 0x41, 0x00, 0x32, 0x36,
)
LUT_BYTES = 153


class Panel:
    size = (NATIVE_HEIGHT, NATIVE_WIDTH)

    def __init__(self, bus, rotation: int = 0):
        self.bus = bus
        # `display.rotation` (P5-18): 0, or 180 for a panel mounted the other way up.
        self.rotation = rotation

    def init(self) -> None:
        bus = self.bus
        bus.open()
        bus.reset(50, 2, 50)
        bus.wait_idle()
        send(bus, 0x12)  # software reset
        bus.wait_idle()
        send(bus, 0x01, 0x27, 0x01, 0x00)  # driver output control: 296 gates
        send(bus, 0x11, 0x03)  # data entry mode: x up, y up
        # The RAM window, the whole panel: x in bytes, y in lines.
        send(bus, 0x44, 0x00, ((NATIVE_WIDTH - 1) >> 3) & 0xFF)
        send(bus, 0x45, 0x00, 0x00, (NATIVE_HEIGHT - 1) & 0xFF, ((NATIVE_HEIGHT - 1) >> 8) & 0xFF)
        send(bus, 0x21, 0x00, 0x80)  # display update control
        send(bus, 0x4E, 0x00)  # RAM x counter
        send(bus, 0x4F, 0x00, 0x00)  # RAM y counter
        bus.wait_idle()
        send(bus, 0x32, *WS_20_30[:LUT_BYTES])  # the waveform
        bus.wait_idle()
        send(bus, 0x3F, WS_20_30[153])
        send(bus, 0x03, WS_20_30[154])  # gate voltage
        send(bus, 0x04, WS_20_30[155], WS_20_30[156], WS_20_30[157])  # source voltages
        send(bus, 0x2C, WS_20_30[158])  # VCOM

    def buffer(self, image) -> bytes:
        """The lying picture as the upright panel's RAM: a quarter turn anticlockwise, one bit a
        pixel, rows from the top, the most significant bit first, 1 white. The finished lying
        picture is turned half a turn first when the panel sits the other way up."""
        if image.size != self.size:
            raise ValueError(f"the image is {image.size}, the panel {self.size}")
        return turned(image.convert("1"), self.rotation).transpose(Image.Transpose.ROTATE_90).tobytes()

    def show(self, image) -> None:
        bus = self.bus
        bus.command(0x24)  # write the black/white RAM
        bus.data(self.buffer(image))
        send(bus, 0x22, 0xC7)  # the full update sequence
        send(bus, 0x20)  # run it
        bus.wait_idle()

    def sleep(self) -> None:
        bus = self.bus
        send(bus, 0x10, 0x01)  # deep sleep; the picture stays
        bus.sleep_ms(2000)
        bus.close()
