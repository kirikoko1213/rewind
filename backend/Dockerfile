FROM golang:1.24-bookworm AS build
WORKDIR /src
COPY go.mod go.sum ./
RUN go mod download
COPY *.go ./
COPY admin ./admin
RUN CGO_ENABLED=1 go build -trimpath -o /rewind-server .

FROM debian:bookworm-slim
RUN apt-get update \
    && apt-get install -y --no-install-recommends ca-certificates curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir /data && chown 10001:10001 /data
COPY --from=build /rewind-server /usr/local/bin/rewind-server
USER 10001:10001
ENV REWIND_SYNC_ADDR=0.0.0.0:8080 REWIND_SYNC_DB=/data/saves.sqlite
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["rewind-server"]
