FROM rust:1.90.0-bookworm
RUN rustup target add wasm32-unknown-unknown && useradd -m -u 15001 worker && mkdir /data && chown worker /data
USER worker
ENV CARGO_HOME=/home/worker/.cargo CARGO_TARGET_DIR=/tmp/build
