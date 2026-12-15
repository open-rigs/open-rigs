import pytest

import open_rigs.devices as devices
from open_rigs.devices import HarpBehavior, HarpDevice, HarpTimestampGeneratorGen3


def concrete_harp_devices() -> list[type[HarpDevice]]:
    return sorted(
        (
            model
            for model in vars(devices).values()
            if isinstance(model, type) and issubclass(model, HarpDevice) and model is not HarpDevice
        ),
        key=lambda model: model.__name__,
    )


HARP_DEVICES = concrete_harp_devices()
OTHER_DEVICES = [model for model in HARP_DEVICES if model is not HarpTimestampGeneratorGen3]


def test_every_harp_device_is_collected():
    names = {model.__name__ for model in HARP_DEVICES}
    assert {"BehaviorBoard", "LicketySplit", "HarpTimestampGeneratorGen3", "HarpStepperDriver"} <= names


@pytest.mark.parametrize("model", HARP_DEVICES, ids=lambda model: model.__name__)
def test_every_harp_device_has_the_field(model: type[HarpDevice]):
    assert "synchronize_clock" in model.model_fields


def test_timestamp_generator_synchronises_by_default():
    generator = HarpTimestampGeneratorGen3.model_validate({"portName": "COM3"})
    assert generator.synchronize_clock is True


@pytest.mark.parametrize("model", OTHER_DEVICES, ids=lambda model: model.__name__)
def test_other_devices_do_not_synchronise_by_default(model: type[HarpDevice]):
    device = model.model_validate({"portName": "COM3"})
    assert device.synchronize_clock is False


def test_explicit_value_overrides_the_generator_default():
    generator = HarpTimestampGeneratorGen3.model_validate({"portName": "COM3", "synchronizeClock": False})
    assert generator.synchronize_clock is False


def test_explicit_value_overrides_the_device_default():
    board = HarpBehavior.model_validate({"portName": "COM3", "synchronizeClock": True})
    assert board.synchronize_clock is True
