# Witforge - AI-Assisted Learning and Course Creation

Witforge (formerly IFA) is a persisted learning platform for educators and learners. Educators can
create a course manually, start from one of seven reusable templates, save a reviewed AI proposal,
or build from supported public source links. Every path leads to the same editable Studio draft,
preview, validation, and publish workflow.

Learners can discover public courses, request or complete enrollment, study authorized lesson
content, submit server-graded quizzes and text assignments, attend scheduled external-link classes,
and see progress backed by PostgreSQL data. AI, research, payment, image, YouTube, and voice tools
remain optional and fail clearly when their credentials or services are unavailable.

## Live Demo

| | |
|---|---|
| **Web app** | https://ifa-ai-red.vercel.app |
| **API** | https://ifa-api-8kgf.onrender.com/api/health |

The demo accounts below are for a dedicated local Development database. Production does not seed or accept these accounts.

> The API runs on Render's free tier and sleeps after ~15 minutes idle. The first request afterwards
> takes about a minute to wake; the health endpoint above is the quickest way to warm it up.

## How It Works

Manual authoring is a first-class path and does not require an AI provider. When AI is configured,
its proposal remains an inspectable draft that the educator must review and edit.

```text
Manual | Template | Reviewed AI | Supported Sources
                       |
                       v
             Persisted Studio Draft
                       |
                Preview + Validate
                       |
                       v
        Published Delivery + Saved Progress
```

1. **Choose a creation path.** Blank manual draft, reusable template, reviewed topic proposal,
   conversation brief, or supported public PDF/text/web sources.
2. **Edit one shared course.** Configure course information, access rules, modules, lessons, MCQs,
   assignments, branding, and external-link live sessions in Studio.
3. **Preview and validate.** Preview reads the actual saved course. Publishing rejects missing
   objectives, incomplete lessons, invalid assessments, unfinished generation, and invalid access settings.
4. **Enroll and learn.** Public, unlisted, private, open, approval, invite, date, capacity, and paid
   pending states are enforced by the API rather than only hidden in the UI.
5. **Persist evidence.** Lesson completion, quiz attempts, assignments, feedback, skills,
   recommendations, and educator metrics derive from saved learner actions.

Source extraction is bounded and source metadata stays attached to the educator project. Witforge
does not claim that model-generated text is a verified citation merely because a source URL exists.

## Features

### Learning experience
- **Home dashboard** with progress and assessment-backed learning suggestions
- **My Courses** (`/courses`) — enrolled, created and completed courses in one library
- **Courses Library** with search, filter and sort
- **My Skills & Skill Profile** with radar charts and per-skill breakdowns
- **Progress Dashboard** with analytics and activity charts
- **Research Workspace** with academic (OpenAlex, Semantic Scholar, arXiv), web and YouTube sources
- **Settings & Preferences** for learning, resources, notifications and theme
- **Global Search Command Palette** (⌘K / Ctrl+K) for keyboard-driven navigation
- **Notification Center** backed by persisted API notifications and a learner profile menu

### AI-powered
- **Optional model pipeline** — conversational brief, course architect, and content builder
- **Shared Studio creation** — `/chat` routes educators to Studio and learners to the course-aware tutor
- **Configured research providers** — OpenAlex, Semantic Scholar, arXiv, Tavily and Wikimedia Commons
- **Educator Studio** — turn linked materials into structured courses: source panel, AI research
  suggestions, conflict/duplicate resolution, blueprint review, background module-by-module
  generation with per-module jobs and notifications
- **YouTube** resource matching, including a preferred channel
- **AI Tutor** — Socratic learning assistant, course-aware
- **Adaptive engine** — assessment-driven content shaping
- **Recommendation engine** — actions linked to persisted weak-skill evidence and matching published metadata

### Social learning
- **Course sharing** with expiring links and backend-enforced visibility/enrollment rules
- **Course marketplace** for discovering educator-published courses
- **Free enrollment** for early access. New paid sales and custom domains are deferred; existing payment records are not converted into free access.
- **Activity stream** for peer activity
- **Peer progress comparison** for skill benchmarking

### Landing page
A standalone marketing page (`client/src/routes/+page.svelte`) with an animated hero, a labeled workflow
preview, and dedicated sections for Educator Studio and attributed research. Fully
theme-aware (light/dark) and reduced-motion aware.

## Technology Stack

### Frontend
- **SvelteKit 2** (Svelte 5) with **TypeScript**
- **Tailwind CSS** with the existing design tokens (internal `ifa-*` names retained for compatibility)
- **Lucide Svelte** icons

### Backend
- **ASP.NET Core** (.NET 10) — Clean/Onion Architecture
- **Entity Framework Core** with **PostgreSQL**
- **Gemini** — `gemini-3.5-flash` (conversation, architecture, tutor)
- **Groq** — configured hosted inference; cross-hosted-provider failover is opt-in
- **Ollama** — optional, zero-cost local provider

### DevOps
- **Docker** & Docker Compose for local development
- **Render** for the API (Docker web service, `render.yaml` blueprint)
- **Vercel** for the frontend (`@sveltejs/adapter-vercel`)

## Getting Started

### Prerequisites
- .NET 10 SDK
- Node.js 18+
- PostgreSQL 14+ (or a hosted Postgres such as Supabase)
- Docker (optional, for containerized development)

### Local Development

1. **Clone and configure**
   ```bash
   git clone https://github.com/NathnelTK/IFA-AI.git
   cd IFA-AI
   cp .env.example .env                      # then fill in real values
   ```
   The API and Docker Compose both read the root `.env`. `JWT_SECRET` must be at least 32
   characters or the API refuses to start.

2. **Backend**
   ```bash
   dotnet restore
   dotnet run --project src/IFA.Worker -- status   # inspect target + pending migrations
   dotnet run --project src/IFA.Worker -- migrate  # one-shot schema owner
   dotnet run --project src/IFA.API                # http://localhost:5011
   ```
    The API never changes schema during startup. Run the status command first, especially when the
    configured target is remote, and take a backup before applying migrations.

3. **Frontend**
   ```bash
   cd client
   npm install
   cp .env.example .env                      # API_INTERNAL_URL, BFF_INTERNAL_SECRET
   npm run dev                               # http://localhost:5173
   ```

4. **Free / local AI (Ollama)** — optional, no API key required

   The LLM gateway supports Ollama as a zero-cost provider. If no AI provider is
   reachable, AI routes return `503 ai_unavailable`; manual and template course
   creation continue to work without synthetic fallback content.

   ```powershell
   # from the repository root
   powershell -ExecutionPolicy Bypass -File scripts/setup-ollama.ps1
   ```

   Then set `AI_DEFAULT_PROVIDER=Ollama` in the root `.env` and restart the API.
   (Prefer a hosted key? Set `GEMINI_API_KEY` or `GROQ_API_KEY` in `.env` instead.)

5. **Docker (optional)**
   ```bash
   docker-compose up
   ```

### Local Wetforge Workshop

For an early-access instance, enable the workspace, opaque session, unified authoring, public presence and immutable release switches on the API and worker **after** migrating. Run the long-lived worker for analysis, email delivery and generation. Configure [Google and educator onboarding](DEPLOYMENT.md#optional-google-sign-in-and-educator-setup) separately. Raw uploads require a private bucket and a working malware scanner; optional transcription additionally requires locally installed tools and a model. See [lesson video setup and limits](docs/lesson-video.md). Leave `Features__Payments`, `Features__Offers` and `Features__CustomDomains` off. The workshop below works without those optional integrations.

Wetforge is a demo organization on Witforge, not a separate deployment. Use a **dedicated local PostgreSQL database** for both the API and migration connection. With `DOTNET_ENVIRONMENT=Development`, run `dotnet run --project src/IFA.Worker -- migrate` once. The same command can be run again without duplicating the organization, restoring removed content, or publishing over edits. If `wetforge` is already reserved by another organization, the seed skips it rather than taking ownership.

For the local API, enable `Features__OpaqueSessions`, `Features__Workspaces`, `Features__UnifiedAuthoring`, `Features__PublicPresence` and `Features__ImmutableReleases` by setting each to `true`. Configure the local auth secrets from `.env.example`, use the same `BFF_INTERNAL_SECRET` in `client/.env`, and use development email delivery (`Email__DeliveryMode=Development`). Start the API and frontend as above. The workshop does not need an AI provider, uploads, payments, a custom domain, or a running background worker. Leave production settings unchanged.

Visit [Wetforge](http://localhost:5173/org/wetforge) and choose **Courses** for [Getting Started with Wetforge](http://localhost:5173/courses/36d4e171-a085-4607-9a3d-c07f41eeb06c). At [Sign in](http://localhost:5173/login), use `ermiyas@ifa.local` / `ifa12345` and select **Wetforge** in the Studio workspace switcher to manage the course or open [Site](http://localhost:5173/studio/site). The educator's individual workspace remains separate. To enroll and save lesson progress instead of previewing as owner, sign in as `nathnel@ifa.local` / `ifa12345`.

### Local witforg Orientation

The same Development migration creates a **separate** organization named `witforg` and the free course **Introduction to Witforge**. It does not replace Wetforge or the educator's individual profile. The seed only runs in Development on a loopback PostgreSQL connection (or local SQLite tests). Set both migration and runtime targets explicitly to a dedicated local database; a `DEMO_DATA_ENABLED` setting alone is not permission to seed production or a remote host.

- Public site: [Home](http://localhost:5173/org/witforg), [About](http://localhost:5173/org/witforg/about), [Courses](http://localhost:5173/org/witforg/courses), [Instructors](http://localhost:5173/org/witforg/instructors).
- Course: [Introduction to Witforge](http://localhost:5173/courses/e5cff8db-3d4c-44ab-8348-d109593f43a1). The seeded course includes a published release and open enrollment.
- Edit: sign in as the local demo educator above, select **witforg**, and open [Studio site](http://localhost:5173/studio/site). Select a page, edit its text or navigation title, save, and reload the corresponding public URL. The instructor directory uses visible profiles on active teaching memberships; [team invitations and roles](http://localhost:5173/studio/team) remain private to verified organization managers.
- Solo educators use the same Studio route with their individual workspace selected. It edits **one** profile at `/e/{slug}`, not organization pages. Newly onboarded owners can prepare a private profile/site draft; verification is required to choose a public URL, publish, or invite a team.

Rerunning the local migration leaves each installed organization's roles, pages (including removals), course edits, and publication choices alone. A workspace, site, historical slug alias, or course-ID collision skips only the affected demo. Keep `Features__CustomDomains=false` on API and worker for the MVP. Studio offers first-party URLs only. With that flag off, custom host resolution/registration, external-site verification/redirect, and custom-host sign-in are unavailable; stored records are retained.

## Environment Variables

### Backend (root `.env`)

```env
# Database
DB_PROVIDER=postgres
DB_HOST=localhost
DB_PORT=5432
DB_NAME=ifa
DB_USER=ifa
DB_PASSWORD=change_me
# Alternative to the DB_* block (takes priority):
# DATABASE_URL=postgresql://user:password@host:port/database

# Auth — minimum 32 characters
JWT_SECRET=replace_with_a_unique_random_secret_of_at_least_32_characters

# LLM providers
AI_DEFAULT_PROVIDER=Groq
AI_ALLOW_CROSS_PROVIDER_FAILOVER=false
GEMINI_API_KEY=your_gemini_api_key
GROQ_API_KEY=your_groq_api_key
OLLAMA_BASE_URL=http://localhost:11434

# External services
SEMANTIC_SCHOLAR_API_KEY=your_semantic_scholar_api_key   # optional, raises rate limits
TAVILY_API_KEY=your_tavily_api_key                       # optional, web/image search
YOUTUBE_API_KEY=your_youtube_api_key

# Payments — Chapa (Telebirr supported). Sandbox by default.
CHAPA_SECRET_KEY=your_chapa_secret_key
CHAPA_BASE_URL=https://api.chapa.co/v1
CHAPA_WEBHOOK_SECRET=your_chapa_webhook_secret

DB_INITIALIZATION_MODE=none

# Production migration does not seed demo accounts or content.

# CORS — comma-separated frontend origins. Required; the API uses
# AllowCredentials(), so a wildcard origin is not accepted.
CORS_ALLOWED_ORIGINS=http://localhost:5173,https://yourapp.vercel.app

ASPNETCORE_ENVIRONMENT=Development
ASPNETCORE_URLS=http://+:8080
```

Connection resolution order: `ConnectionStrings:DefaultConnection` → `DATABASE_URL` → the `DB_*`
values. Provider tuning lives in `src/IFA.API/appsettings.json` (models, per-pipeline provider).

### Frontend (`client/.env`)

```env
API_INTERNAL_URL=http://localhost:5011
BFF_INTERNAL_SECRET=replace_with_the_same_32_character_secret_used_by_the_api
PUBLIC_AUTH_ORIGIN=http://localhost:5173
```

## Deployment

### Backend → Render

The API deploys as a Docker web service driven by [`render.yaml`](render.yaml):

- Build: `docker/Dockerfile.backend`, context `.`
- Health check: `/api/health`
- Region: `frankfurt` (co-located with the Supabase project in `eu-central-1`)

1. Render Dashboard → **New → Blueprint** → select this repository.
2. Supply the values marked `sync: false` (database credentials, `JWT_SECRET`, AI keys, and
   `CORS_ALLOWED_ORIGINS` set to your Vercel domain).
3. Deploy, then confirm `https://<service>.onrender.com/api/health` returns 200.

Two operational notes:

- **Ports.** Render assigns `$PORT` (default **10000**), not 8080. `Dockerfile.backend` binds to
  `${ASPNETCORE_URLS:-http://+:${PORT:-8080}}`, so it works on Render and on local Docker. The image
  also installs `icu-libs` — the Alpine .NET runtime calls `FailFast` at startup without ICU, because
  globalization is not set to invariant.
- **Env var changes do not redeploy.** After editing variables (via dashboard or API), trigger a
  manual deploy from the Render dashboard or the API.

### Frontend → Vercel

1. **New Project** → import this repository.
2. Set **Root Directory** to `client`.
3. Add server-side `API_INTERNAL_URL` and `BFF_INTERNAL_SECRET`, plus public `PUBLIC_AUTH_ORIGIN`.
4. Deploy.

`client/svelte.config.js` selects the adapter automatically: `@sveltejs/adapter-vercel` when Vercel
sets `VERCEL=1`, and `@sveltejs/adapter-node` everywhere else — so the same source builds for Vercel,
for `npm run preview`, and for `docker/Dockerfile.frontend` (which runs `node build`).

Finally, add the Vercel domain(s) to `CORS_ALLOWED_ORIGINS` on the API. Each Vercel branch preview
gets its own hostname, so add any preview domains you intend to use.

## Database & Schema

One process owns schema changes: `dotnet run --project src/IFA.Worker -- migrate`. API and worker
runtime startup are read-only with respect to schema. `dotnet run --project src/IFA.Worker -- status`
prints the sanitized host/database and pending migration IDs before any mutation. Do not reset or drop
an existing schema; back it up, rehearse the additive migration, then run the one-shot owner.

When a schema is stale, API routes return `503 database_migrations_pending` with the exact migration
command instead of surfacing missing-column SQL errors. The production migration never installs demo accounts.

## Project Structure

```
IFA-AI/
├── client/                       # SvelteKit frontend
│   ├── src/
│   │   ├── lib/
│   │   │   ├── components/      # Shell, header, hero, chat, cards
│   │   │   ├── stores/          # Courses, UI/theme, preferences
│   │   │   └── api/             # Typed same-origin BFF client
│   │   └── routes/              # Pages (home, courses, skills, progress, ...)
│   ├── static/
│   └── svelte.config.js         # adapter-node / adapter-vercel switch
├── src/
│   ├── IFA.Domain/               # Entities
│   ├── IFA.Application/          # Use cases and interfaces
│   ├── IFA.Infrastructure/       # EF Core, AI providers, research, generation
│   └── IFA.API/                  # Web API, controllers, startup
├── docker/                       # Dockerfile.backend / Dockerfile.frontend
├── docs/                         # Pitch deck, changelog
├── scripts/                      # Ollama setup, changelog, SQL helpers
├── render.yaml                   # Render Blueprint (API)
└── docker-compose.yml
```

## Scripts

### Root
```bash
npm run changelog:add     # Add changelog entry
npm run changelog:verify  # Verify changelog format
```

### AI / Maintenance (scripts/)
```powershell
scripts/setup-ollama.ps1           # Install/verify a free local model (Ollama)
```
```sql
-- preview + remove duplicate courses (keeps the oldest per title)
scripts/cleanup-duplicate-courses.sql
```

### Backend
```bash
dotnet build              # Build solution
dotnet run --project src/IFA.Worker -- status
dotnet run --project src/IFA.Worker -- migrate
dotnet run --project src/IFA.API
```

### Frontend
```bash
npm run dev               # Start dev server
npm run build             # Production build (adapter-node locally)
npm run preview           # Serve the production build
npm run check             # Type-check with svelte-check
```

## Documentation

- [Upgrade audit and delivery](docs/WITFORGE_UPGRADE.md) — implemented slice, verification, and remaining dependencies
- [Demo script](docs/DEMO_SCRIPT.md) — a single end-to-end use case for presenting Witforge
- [Pitch deck](docs/PITCH_DECK.md) — problem, solution, architecture, roadmap
- [Changelog](docs/stark-changelog.md) — milestone history
- [Implementation plan](IFA_AI_Learning_Companion_Implementation_Plan_v3.md) — design and PR tracking

## Acknowledgments

- Gemini AI · Groq AI · Ollama
- OpenAlex · Semantic Scholar · arXiv · Tavily · Wikimedia Commons
- Chapa (Telebirr)
