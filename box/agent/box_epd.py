"""The e-paper panel's wires (P5-13): what the two driver modules (box_epd_waveshare_*.py) talk
through. One `Bus` is the Waveshare e-Paper Driver HAT on its 9-pin lead as the enclosure wires it
(hardware/enclosure/BOM.md): SPI0 CE0 for MOSI, SCLK and CS, and four GPIOs — DC 25, RST 17,
BUSY 24, PWR 18 — Waveshare's own defaults (epdconfig.py of the reference code, class RaspberryPi).

The reference code drives the pins through gpiozero; the box uses Debian's python3-libgpiod and
python3-spidev (no pip), and finds the GPIO chip by its label, `pinctrl-rp1` on a Pi 5, never by
its number (the number moved between kernels). The hardware modules are imported when the bus is
opened, so the tests — and a box without a display — never need them.

A driver gets: `open()` (the lines, the HAT's power, the SPI device), `reset(high_ms, low_ms,
after_ms)`, `command(byte)`, `data(bytes)` (one SPI transfer, DC high), `wait_idle()` (BUSY is
high while the controller works on both supported panels) and `close()` (RST, DC and PWR low —
the HAT draws nothing — and everything released).
"""

import glob
import time

PIN_RST = 17
PIN_DC = 25
PIN_BUSY = 24
PIN_PWR = 18
SPI_BUS = 0
SPI_DEVICE = 0
SPI_HZ = 4_000_000
GPIO_CHIP_LABEL = "pinctrl-rp1"
# A refresh takes 2 to 4 s; a panel that stays busy this long is not there or not well.
BUSY_TIMEOUT_SECONDS = 30


class PanelError(Exception):
    """The panel cannot be reached or does not answer; the text says which."""


class Bus:
    def __init__(self):
        self.lines = None
        self.spi = None
        self.value = None

    def open(self) -> None:
        if self.lines is not None:
            return
        import gpiod
        import spidev
        from gpiod.line import Direction, Value
        self.value = Value
        chip = None
        for path in sorted(glob.glob("/dev/gpiochip*")):
            if not gpiod.is_gpiochip_device(path):
                continue
            with gpiod.Chip(path) as candidate:
                if candidate.get_info().label == GPIO_CHIP_LABEL:
                    chip = path
                    break
        if chip is None:
            raise PanelError(f"no GPIO chip labelled {GPIO_CHIP_LABEL}")
        low = gpiod.LineSettings(direction=Direction.OUTPUT, output_value=Value.INACTIVE)
        self.lines = gpiod.request_lines(chip, consumer="box-display", config={
            PIN_RST: low,
            PIN_DC: low,
            # The HAT's supply: on for as long as the bus is open.
            PIN_PWR: gpiod.LineSettings(direction=Direction.OUTPUT, output_value=Value.ACTIVE),
            PIN_BUSY: gpiod.LineSettings(direction=Direction.INPUT),
        })
        try:
            self.spi = spidev.SpiDev()
            self.spi.open(SPI_BUS, SPI_DEVICE)
            self.spi.max_speed_hz = SPI_HZ
            self.spi.mode = 0b00
        except OSError as error:
            self.close()
            raise PanelError(f"/dev/spidev{SPI_BUS}.{SPI_DEVICE}: {error} (dtparam=spi=on?)") from error

    def close(self) -> None:
        if self.spi is not None:
            try:
                self.spi.close()
            except OSError:
                pass
            self.spi = None
        if self.lines is not None:
            for pin in (PIN_RST, PIN_DC, PIN_PWR):
                self.lines.set_value(pin, self.value.INACTIVE)
            self.lines.release()
            self.lines = None

    def sleep_ms(self, ms: int) -> None:
        time.sleep(ms / 1000)

    def reset(self, high_ms: int, low_ms: int, after_ms: int) -> None:
        self.lines.set_value(PIN_RST, self.value.ACTIVE)
        self.sleep_ms(high_ms)
        self.lines.set_value(PIN_RST, self.value.INACTIVE)
        self.sleep_ms(low_ms)
        self.lines.set_value(PIN_RST, self.value.ACTIVE)
        self.sleep_ms(after_ms)

    def command(self, byte: int) -> None:
        self.lines.set_value(PIN_DC, self.value.INACTIVE)
        self.spi.writebytes([byte])

    def data(self, values) -> None:
        self.lines.set_value(PIN_DC, self.value.ACTIVE)
        self.spi.writebytes2(values)

    def busy(self) -> bool:
        return self.lines.get_value(PIN_BUSY) == self.value.ACTIVE

    def wait_idle(self) -> None:
        deadline = time.monotonic() + BUSY_TIMEOUT_SECONDS
        while self.busy():
            if time.monotonic() > deadline:
                raise PanelError(f"BUSY stayed high for {BUSY_TIMEOUT_SECONDS} s (is the display connected?)")
            self.sleep_ms(10)


def turned(image, rotation: int):
    """The finished picture as the glass must get it (P5-18, `display.rotation`): as drawn for 0,
    turned half a turn for 180 — a panel that sits the other way up in its enclosure. Half a turn
    moves the pixel at x, y to width − 1 − x, height − 1 − y and loses none; every driver calls
    this on the whole picture just before it packs the panel's RAM, so nothing that draws a
    screen knows about the setting."""
    if rotation == 0:
        return image
    if rotation == 180:
        from PIL import Image
        return image.transpose(Image.Transpose.ROTATE_180)
    raise ValueError(f"the rotation is {rotation!r}, a panel turns 0 or 180")


def send(bus, command: int, *parameters: int) -> None:
    """One command and its parameters, each parameter a transfer of its own, as the reference
    code sends them."""
    bus.command(command)
    for value in parameters:
        bus.data([value])
