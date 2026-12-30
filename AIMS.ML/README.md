# AIMS.ML — SmartStock Demand Forecasting Service

FastAPI sidecar serving `artifacts/aims_demand_xgb.ubj` (native XGBoost UBJSON model) for SmartStock.

## Endpoints

- `GET /health` — model readiness, version, and feature count check.
- `POST /api/v1/forecast` — recursive 1–7 day daily demand forecast. Requires at least 28 calendar days of history ending the day before `forecast_start_date`.

## Run locally

```powershell
cd AIMS.ML
python -m venv .venv
.\.venv\Scripts\Activate.ps1
pip install -r requirements.txt
uvicorn app.main:app --host 127.0.0.1 --port 8000
```

Optional environment variables:

- `AIMS_MODEL_DIR` — override the artifacts directory (defaults to `./artifacts`).
- `AIMS_ML_API_KEY` — when set, `POST /api/v1/forecast` requires matching `X-API-Key` header.

## Important Model Limitation

`aims_demand_xgb.ubj` is trained on the Kaggle Store Sales dataset (`store_nbr × product family`, `log1p` target, `xgboost==3.4.1`), not individual SmartStock SKUs. Map SmartStock categories to `family_code` in `AIMS.Web.Ui/appsettings.json` (`DemandForecast:CategoryFamilyMap`) and review local `ForecastMetric` values (`Mae`, `Wape`) before relying on forecasts in production.
