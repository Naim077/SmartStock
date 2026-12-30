import os
import secrets
from functools import lru_cache

from fastapi import Depends, FastAPI, Header, HTTPException

from .predictor import DemandPredictor
from .schemas import ForecastRequest, ForecastResponse

app = FastAPI(
    title="SmartStock Demand Forecasting API",
    version="1.0.0",
    description="Serves aims_demand_xgb.ubj for SmartStock demand forecasting.",
)


@lru_cache(maxsize=1)
def get_predictor() -> DemandPredictor:
    return DemandPredictor()


def verify_api_key(x_api_key: str | None = Header(default=None)):
    expected = os.getenv("AIMS_ML_API_KEY", "").strip()
    if expected and (not x_api_key or not secrets.compare_digest(x_api_key, expected)):
        raise HTTPException(status_code=401, detail="Invalid or missing X-API-Key")


@app.get("/health")
def health():
    try:
        return get_predictor().health()
    except Exception as exc:
        raise HTTPException(status_code=503, detail=f"Model unavailable: {exc}") from exc


@app.post("/api/v1/forecast", response_model=ForecastResponse, dependencies=[Depends(verify_api_key)])
def create_forecast(request: ForecastRequest):
    try:
        return get_predictor().forecast(
            product_id=request.product_id,
            store_nbr=request.store_nbr,
            family_code=request.family_code,
            forecast_start_date=request.forecast_start_date,
            history_points=[(point.date, point.sales) for point in request.history],
            horizon=request.horizon,
            future_onpromotion=request.future_onpromotion,
        )
    except (ValueError, FileNotFoundError) as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc
    except Exception as exc:
        raise HTTPException(status_code=500, detail=f"Forecast generation failed: {exc}") from exc
