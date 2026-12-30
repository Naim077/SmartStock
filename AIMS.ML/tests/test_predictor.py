from datetime import date, timedelta

import pytest
from fastapi import HTTPException

from app.main import create_forecast, health
from app.schemas import ForecastRequest


def test_health_reports_ready():
    body = health()
    assert body["status"] == "ready"
    assert body["feature_count"] == 17
    assert body["model_format"] == "ubjson"


def test_forecast_returns_horizon_days():
    start = date(2026, 12, 30)
    history = [
        {"date": (start - timedelta(days=i)).isoformat(), "sales": float(5 + (i % 7))}
        for i in range(30, 0, -1)
    ]
    req = ForecastRequest(
        product_id=1,
        store_nbr=1,
        family_code=12,
        forecast_start_date=start,
        history=history,
        horizon=7,
    )
    body = create_forecast(req)
    assert body["product_id"] == 1
    assert len(body["forecasts"]) == 7
    assert all(day["predicted_qty"] >= 0 for day in body["forecasts"])


def test_forecast_rejects_short_history():
    start = date(2026, 12, 30)
    history = [
        {"date": (start - timedelta(days=i)).isoformat(), "sales": 3.0}
        for i in range(10, 0, -1)
    ]
    req = ForecastRequest(
        product_id=1,
        store_nbr=1,
        family_code=12,
        forecast_start_date=start,
        history=history,
        horizon=7,
    )
    with pytest.raises(HTTPException) as exc:
        create_forecast(req)
    assert exc.value.status_code == 422
