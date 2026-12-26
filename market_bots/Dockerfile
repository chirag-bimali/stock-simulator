FROM python:3.13-slim
ENV PYTHONUNBUFFERED=1 PYTHONDONTWRITEBYTECODE=1
WORKDIR /app
COPY *.py market_bots/
RUN mkdir /state /plans && chown 10001:10001 /state /plans
USER 10001:10001
ENTRYPOINT ["python", "-m", "market_bots.worker"]
