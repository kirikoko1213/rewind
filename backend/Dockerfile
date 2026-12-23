FROM golang:1.24-bookworm AS source
WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download
COPY internal ./internal

FROM source AS migration-build
COPY cmd/migrate-sqlite ./cmd/migrate-sqlite
RUN CGO_ENABLED=1 go build -trimpath -o /rewind-migrate-sqlite ./cmd/migrate-sqlite

FROM debian:bookworm-slim AS sqlite-migration
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY --from=migration-build /rewind-migrate-sqlite /usr/local/bin/rewind-migrate-sqlite
ENTRYPOINT ["rewind-migrate-sqlite"]

FROM source AS build
COPY *.go ./
COPY admin ./admin
RUN CGO_ENABLED=0 go build -trimpath -o /rewind-server .

FROM debian:bookworm-slim
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=build /rewind-server /usr/local/bin/rewind-server
USER 10001:10001
ENV REWIND_SYNC_ADDR=0.0.0.0:8080
EXPOSE 8080
ENTRYPOINT ["rewind-server"]
