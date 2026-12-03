# IFA-AI Production Deployment Guide

## Overview

IFA (Intelligent Future Academy) is an AI-powered adaptive learning companion built with .NET 10 and SvelteKit. This guide covers production deployment with PostgreSQL.

## Architecture

### Backend (.NET 10)
- **Clean Architecture** with Domain, Application, Infrastructure, and API layers
- **Entity Framework Core** with PostgreSQL
- **JWT Authentication** with secure token management
- **Multi-Model AI Pipeline**: Gemini, Groq, and Ollama LLM providers
- **RESTful API** with comprehensive endpoints

### Frontend (SvelteKit)
- **Modern SvelteKit** application with TypeScript
- **Tailwind CSS** for styling
- **Component-based architecture**
- **Responsive design** for all devices

### Database
- **PostgreSQL** primary database (production)
- **SQLite** fallback for local development
- **Entity Framework migrations** for schema management

## Prerequisites

### Required Software
- **.NET 10 SDK** or later
- **Node.js 18+** with npm
- **PostgreSQL 12+** database server
- **Docker** and Docker Compose (optional)

### API Keys
- **Groq API Key** and **ScholarXiv API Key** are used for the Ethiopian entrance-exam tutor, research, and module generation.
- **YouTube API Key** is optional; no video results are returned when it is not configured.
- **Gemini API Key** is optional for the other AI pipelines.

## Environment Configuration

### Optional Google Sign-In and Educator Setup

Google is disabled by default. Email/password works independently. Apply the consolidated migration with the normal release migrator before enabling the new paths.

- Create a Google OAuth **Web application** client. Register the exact first-party app callback, e.g. `https://app.witforge.com/auth/google/callback`. The API also accepts `http://localhost:5173/auth/google/callback` in Development, not HTTP in production. No wildcards, custom organization domains, or user-supplied redirects.
- On the **API only**, set `Auth__Google__ClientId`, `Auth__Google__ClientSecret`, and `Auth__Google__RedirectUri`. Set `Features__OpaqueSessions=true`, configure the API app-host allowlist (`Auth__AppHosts__0`), and use the same first-party origin on the BFF. Allow outbound HTTPS to Google's OIDC discovery, signing keys and token endpoints. Do not put the Google secret in a `PUBLIC_` variable or a frontend bundle.
- Use the existing BFF configuration: `API_INTERNAL_URL` points to the trusted API; API and BFF share a strong `BFF_INTERNAL_SECRET`. Use TLS or an authenticated private transport, set the SvelteKit deployment origin correctly, and do not log callback query strings, exchange bodies, cookies or credentials at the proxy. Configure `AUTH_CONTEXT_PEPPER`, a persistent 32-byte base64 `AUTH_DATA_PROTECTION_KEY`, and the existing verification mail worker/transport for opaque sessions.
- Only the backend redeems the authorization code, validates the signed Google ID token (issuer, audience, lifetime, nonce, subject and verified email), and issues a normal host-scoped Witforge session. A ten-minute encrypted HttpOnly transaction cookie binds the state and S256 PKCE verifier to the initiating browser. Google tokens are not stored or returned. Matching email never links existing credentials, and Google-only accounts do not acquire a password through recovery. Accounts with MFA still complete Witforge MFA. Google accounts using a non-hosted third-party email must verify it through Witforge mail before sign-in.
- New educator signups get first-run setup when `Features__Workspaces=true` and `Features__UnifiedAuthoring=true`. `Features__PublicPresence=true` also enables the optional draft profile/site editor. Selecting an organization creates a **new, unverified** workspace; it does not join an existing organization. Skipping profile setup allows private manual course drafts only. Full editing, publishing and team authority still require the existing review or owner-invitation process. Existing accounts are not re-onboarded.

For a closed pilot, **only after the administrator has actually reviewed the educator and their proposed new workspace**, the API accepts an optional, default-empty advance-approval list. This is a real verification decision, not a mailing list: a matched account receives the normal Educator role and Owner membership of that new workspace, including its publishing permissions. It never receives platform admin rights or control of an existing organization. Leave the list empty for draft-only access.

| API-only setting | Meaning |
| --- | --- |
| `Auth__PreapprovedEducators__0__Email` | One exact, independently verified mailbox. No domains, wildcards, aliases or client assertions. |
| `Auth__PreapprovedEducators__0__WorkspaceType` | `Individual` (default) or `Organization`. |
| `Auth__PreapprovedEducators__0__OrganizationName` | For Organization, the exact pre-reviewed **new** organization name. An omitted name at onboarding uses this value; an existing organization name or different submitted name does not match. |

Use subsequent numeric indices for additional decisions. Approval is redeemed only during first setup of an eligible new account with an active host-scoped session. The decision is recorded in audit history and cannot be replayed. Other sessions must sign in again after the role change. Remove unused entries promptly; removing a redeemed entry is not revocation: use normal administrative role/workspace controls. Nonmatches keep private drafts and the normal review path.

### 1. Environment Variables

Copy `.env.example` to `.env` and configure:

```bash
# Database Configuration (PostgreSQL for Production)
DB_PROVIDER=postgres
DB_HOST=your-postgres-host
DB_PORT=5432
DB_NAME=ifa_production
DB_USER=your_db_user
DB_PASSWORD=your_secure_password

# JWT Security
JWT_SECRET=replace_with_a_unique_random_secret_of_at_least_32_characters

# AI Providers
GEMINI_API_KEY=your_gemini_api_key
GROQ_API_KEY=your_groq_api_key
SCHOLARXIV_API_KEY=your_scholarxiv_api_key
OLLAMA_BASE_URL=http://localhost:11434
AI_DEFAULT_PROVIDER=Groq

# External Services
YOUTUBE_API_KEY=your_youtube_api_key

# CORS Configuration
CORS_ALLOWED_ORIGINS=https://yourapp.com,https://www.yourapp.com

# Application Settings
ASPNETCORE_ENVIRONMENT=Production
ASPNETCORE_URLS=https://+:443;http://+:80
```

The API seeds a public 12-week Ethiopian Grade 12 Natural Science preparation outline at startup. Lessons and quizzes are created on demand and require working Groq and ScholarXiv credentials. The outline is an independent study plan, not an official Ministry of Education syllabus or exam paper.

### 2. Database Setup

#### Option A: Using Docker Compose
```bash
# Start PostgreSQL container
docker-compose up postgres -d

# The database will be created automatically when the API starts
```

#### Option B: Manual PostgreSQL Setup
```sql
-- Connect to PostgreSQL as admin user
CREATE DATABASE ifa_production;
CREATE USER ifa_user WITH PASSWORD 'secure_password';
GRANT ALL PRIVILEGES ON DATABASE ifa_production TO ifa_user;
```

## Deployment Options

### Option 1: Docker Deployment (Recommended)

#### 1. Build and Run with Docker Compose
```bash
# Clone the repository
git clone https://github.com/your-org/ifa-ai.git
cd ifa-ai

# Configure environment variables
cp .env.example .env
# Edit .env with your production values

# Build and start all services
docker-compose up --build -d

# Check service status
docker-compose ps
```

#### 2. Access the Application
- **API**: http://localhost:5011
- **Web App**: http://localhost:5173
- **API Documentation**: http://localhost:5011/swagger

### Option 2: Manual Deployment

#### 1. Backend Deployment
```bash
# Navigate to API directory
cd src/IFA.API

# Restore dependencies
dotnet restore

# Build the application
dotnet build --configuration Release

# Run database migrations
dotnet ef database update --project ../IFA.Infrastructure

# Publish the application
dotnet publish --configuration Release --output ./publish

# Run the application
cd publish
dotnet IFA.API.dll
```

#### 2. Frontend Deployment
```bash
# Navigate to client directory
cd client

# Install dependencies
npm install

# Build for production
npm run build

# Serve the built application (using a static file server)
npm run preview
```

## Production Considerations

### Security
- **Never commit** `.env` files to version control
- Use **strong JWT secrets** (minimum 32 characters)
- **Enable HTTPS** in production environments
- **Rotate API keys** regularly
- **Validate CORS origins** for your domain

### Database
- **Use PostgreSQL** in production (SQLite is development-only)
- **Enable connection pooling** for better performance
- **Set up automated backups**
- **Monitor database performance**

### Monitoring
- **Health Check Endpoint**: `/api/health`
- **Application Insights** or equivalent logging
- **Database connection monitoring**
- **API response time tracking**

### Scaling
- **Use reverse proxy** (nginx, Apache) for static files
- **Configure load balancing** for multiple API instances
- **Database read replicas** for high traffic
- **CDN** for static assets

## API Endpoints

### Authentication
- `POST /api/auth/register` - User registration
- `POST /api/auth/login` - User login
- `POST /api/auth/demo-login` - Demo access
- `GET /api/auth/me` - Get current user profile

### Core Features
- `/api/courses` - Course management
- `/api/ai` - AI tutoring and assistance
- `/api/research` - Academic research integration
- `/api/recommendations` - Personalized recommendations
- `/api/health` - System health check

## Troubleshooting

### Common Issues

#### Database Connection Issues
```bash
# Check PostgreSQL status
systemctl status postgresql

# Test connection string
psql -h your-host -p 5432 -U your-user -d your-database
```

#### Missing API Keys
- Verify all required API keys are set in `.env`
- Check API key permissions and quotas
- Ensure keys are properly formatted

#### CORS Errors
- Add your domain to `CORS_ALLOWED_ORIGINS`
- Ensure protocol (http/https) matches
- Check for trailing slashes in URLs

### Logs and Debugging
```bash
# View Docker Compose logs
docker-compose logs api
docker-compose logs web

# Check application logs
tail -f /var/log/ifa/api.log

# Enable detailed logging
export ASPNETCORE_ENVIRONMENT=Development
```

## Maintenance

### Database Migrations
```bash
# Create new migration
dotnet ef migrations add MigrationName --project src/IFA.Infrastructure

# Apply migrations to production
dotnet ef database update --project src/IFA.Infrastructure
```

### Updates
```bash
# Pull latest code
git pull origin main

# Rebuild and restart services
docker-compose down
docker-compose up --build -d
```

## Support

For deployment issues or questions:
- Check the [GitHub Issues](https://github.com/your-org/ifa-ai/issues)
- Review the application logs
- Verify environment configuration

## Security Notice

This application handles user data and AI interactions. Ensure:
- All environment variables are properly secured
- Database connections use encrypted connections
- HTTPS is enabled for all production traffic
- Regular security updates are applied
