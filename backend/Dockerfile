FROM golang:1.24-bookworm AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download
COPY *.go ./
COPY admin ./admin
RUN CGO_ENABLED=1 go build -trimpath -o /fc-sync .

FROM debian:bookworm-slim
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir /data && chown 10001:10001 /data
COPY --from=build /fc-sync /usr/local/bin/fc-sync
USER 10001:10001
ENV FC_SYNC_ADDR=0.0.0.0:8080 FC_SYNC_DB=/data/saves.sqlite
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["fc-sync"]
