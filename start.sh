#!/usr/bin/env bash
# Starts the backend API and the frontend web app together.
# Press Ctrl+C to stop both.
set -e
cd "$(dirname "$0")"

/home/ubuntu/.dotnet/dotnet run --project backend/src/StockExchange.Api &
API_PID=$!
trap "kill $API_PID 2>/dev/null" EXIT

cd frontend
npm run dev
