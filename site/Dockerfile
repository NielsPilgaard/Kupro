# Public site image (ADR-017). Build context = repo root: the site imports web/src/styles/tokens.css and the import
# sources' marks in web/src/assets/marks/.
# Bun tag pinned to "packageManager" in site/package.json.
FROM oven/bun:1.4.5-alpine AS build
WORKDIR /app/site

COPY site/package.json site/bun.lock ./
RUN bun install --frozen-lockfile

COPY web/src/styles/tokens.css ../web/src/styles/tokens.css
COPY web/src/assets/marks/ ../web/src/assets/marks/
COPY site/ .
# Canonical URLs and the app link; set by the AppHost from the deploy parameters.
ARG SITE_URL=http://localhost:4321
ARG PUBLIC_APP_URL=http://localhost:5180
ENV SITE_URL=$SITE_URL PUBLIC_APP_URL=$PUBLIC_APP_URL ASTRO_TELEMETRY_DISABLED=1
RUN bun run build
# The CSP lets the beta page post to the app's API (task 040): its origin, without a path.
RUN origin=$(printf '%s' "$PUBLIC_APP_URL" | sed -E 's#^(https?://[^/]+).*#\1#') \
    && sed -i "s#__APP_ORIGIN__#${origin}#" headers.conf && ! grep -q __APP_ORIGIN__ headers.conf
# English page -> Danish twin, for the language auto-pick (integrations/lang.mjs); nginx config, not a page.
RUN mv dist/lang.conf lang.conf

FROM nginx:1.31-alpine AS runtime
COPY --from=build /app/site/dist /usr/share/nginx/html
COPY --from=build /app/site/headers.conf /etc/nginx/snippets/headers.conf
COPY --from=build /app/site/lang.conf /etc/nginx/snippets/lang.conf
COPY site/lang-pick.conf /etc/nginx/snippets/lang-pick.conf
COPY site/nginx.conf /etc/nginx/conf.d/default.conf
EXPOSE 80
