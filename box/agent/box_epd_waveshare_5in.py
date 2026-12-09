"""The Waveshare 5inch e-Paper HAT (960 × 552, black/white), the enclosure's display (P5-13).

The command sequence is Waveshare's reference driver for this panel, rewritten to the box's
conventions: E-paper_Separate_Program/5inch_e-Paper/RaspberryPi_JetsonNano/python/lib/
waveshare_epd/epd5in0.py, V1.0 of 2025-11-04, read at github.com/waveshareteam/e-Paper commit
d28b3c4cfc78eef1c6cd6e6e3013654e449d2864 (MIT, "Waveshare team"). Only the full refresh is
taken (`init`, `display`, `sleep`); the fast and partial modes are not used (P5-13: no partial
refresh). The reference code does not name the controller; the commands are the ones it sends
(0x12 after the reset, 0x24 the picture's RAM, 0x22/0x20 the update, 0x10 deep sleep), and the
comments here say what the same numbers mean in the 2.9" driver's comments. The reference sends
no waveform table for the full refresh: update sequence 0xF7 runs the one the controller holds.

The interface every driver has: `size`, `init()`, `show(image)`, `sleep()`.
"""

from box_epd import send, turned

WIDTH = 960
HEIGHT = 552


class Panel:
    size = (WIDTH, HEIGHT)

    def __init__(self, bus, rotation: int = 0):
        self.bus = bus
        # `display.rotation` (P5-18): 0, or 180 for a panel mounted the other way up.
        self.rotation = rotation

    def init(self) -> None:
        bus = self.bus
        bus.open()
        bus.reset(20, 2, 20)
        bus.wait_idle()
        send(bus, 0x12)  # software reset
        bus.wait_idle()
        send(bus, 0x18, 0x80)  # the built-in temperature sensor
        send(bus, 0x0C, 0xAE, 0xC7, 0xC3, 0xC0, 0x80)  # booster soft start
        send(bus, 0x01, (HEIGHT - 1) % 256, (HEIGHT - 1) // 256, 0x02)  # driver output control
        send(bus, 0x11, 0x01)  # data entry mode: x up, y down
        send(bus, 0x44, 0x00, 0x00, (WIDTH - 1) % 256, (WIDTH - 1) // 256)  # RAM x window
        send(bus, 0x45, (HEIGHT - 1) % 256, (HEIGHT - 1) // 256, 0x00, 0x00)  # RAM y window
        send(bus, 0x4E, 0x00, 0x00)  # RAM x counter
        send(bus, 0x4F, 0x00, 0x00)  # RAM y counter
        bus.wait_idle()
        send(bus, 0x3C, 0x01)  # border waveform

    def buffer(self, image) -> bytes:
        """The image as the panel's RAM: one bit a pixel, rows from the top, the most significant
        bit first, 1 white — what PIL's mode "1" packs. The finished picture is turned first when
        the panel sits the other way up."""
        if image.size != self.size:
            raise ValueError(f"the image is {image.size}, the panel {self.size}")
        return turned(image.convert("1"), self.rotation).tobytes()

    def show(self, image) -> None:
        bus = self.bus
        bus.command(0x24)  # write the black/white RAM
        bus.data(self.buffer(image))
        send(bus, 0x22, 0xF7)  # the full update sequence, with the controller's own waveform
        send(bus, 0x20)  # run it
        bus.wait_idle()

    def sleep(self) -> None:
        bus = self.bus
        send(bus, 0x10, 0x01)  # deep sleep; the picture stays
        bus.sleep_ms(2000)
        bus.close()
