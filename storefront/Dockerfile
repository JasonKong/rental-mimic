# syntax=docker/dockerfile:1
# The storefront (M11) on its own: Next.js's standalone server, built with the pnpm version
# package.json names. It reads the API at API_URL when it runs; nothing about the API is built in.
# Build and run it with the app: docker compose --profile app up --build

FROM node:24-alpine AS build
WORKDIR /src
RUN corepack enable
ENV NEXT_TELEMETRY_DISABLED=1
COPY package.json pnpm-lock.yaml pnpm-workspace.yaml ./
RUN pnpm install --frozen-lockfile
COPY . .
RUN pnpm build

FROM node:24-alpine
WORKDIR /app
# HOSTNAME: Docker sets it to the container's id, and the server would listen on that address alone.
ENV NODE_ENV=production NEXT_TELEMETRY_DISABLED=1 PORT=3000 HOSTNAME=0.0.0.0
# The server keeps its cached API reads under .next/cache, so its user owns the app's files.
COPY --from=build --chown=node:node /src/.next/standalone ./
COPY --from=build --chown=node:node /src/.next/static ./.next/static
# public/ holds the card pages are shared with; the standalone server leaves it out, so copy it.
COPY --from=build --chown=node:node /src/public ./public
USER node
EXPOSE 3000
CMD ["node", "server.js"]
