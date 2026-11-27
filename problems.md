# AccessLearn Ethiopia

## Complete Hackathon Problem Definition and Requirements

**Project Category:** Accessible Learning Media  
**Target Environment:** Ethiopia  
**Project Type:** Embeddable Educational Accessibility Platform  
**Development Approach:** Modular, API-driven and offline-first

---

# 1. Problem Overview

## 1.1 Problem Statement

Educational content is not equally accessible to everyone.

Learners who are Deaf, hard of hearing, blind, visually impaired, or living in areas with limited internet connectivity often face significant barriers when accessing digital educational materials.

Many educational platforms primarily depend on conventional video and document formats without providing the accessibility features required by these learners.

Common accessibility limitations include:

- Educational videos without Ethiopian Sign Language interpretation.
    
- Missing English and Amharic subtitles.
    
- Video players that are difficult or impossible to operate using a keyboard or screen reader.
    
- Lack of audio descriptions for important visual information.
    
- Educational documents that are not properly structured for assistive technologies.
    
- Limited or nonexistent offline learning capabilities.
    
- Large media files that are difficult to access using low-cost Android devices and slow 3G connections.
    

These limitations prevent many learners from accessing the same educational opportunities as other students.

Additionally, educational institutions already operate their own learning platforms. A new accessibility solution should therefore integrate into existing platforms instead of requiring institutions to replace their current systems.

## 1.2 Core Problem

How can we build an embeddable, inclusive and offline-first educational accessibility solution that transforms ordinary educational media into accessible learning experiences for Deaf, hard-of-hearing, blind, visually impaired and low-connectivity learners?

The solution must work inside the Savanna starter and be installable on other websites through a simple integration mechanism.

---

# 2. Proposed Solution

## AccessLearn Ethiopia

AccessLearn is an embeddable educational accessibility platform that transforms existing educational videos, audio and documents into multiple accessible formats.

The platform enables educators to provide learning materials that accommodate different accessibility requirements without having to create entirely separate educational content for every learner.

Educators provide their original educational content, and the platform processes it into accessible formats such as:

- English captions.
    
- Amharic captions.
    
- Synchronized transcripts.
    
- Ethiopian Sign Language interpretation.
    
- Audio descriptions.
    
- Accessible HTML documents.
    
- Tagged PDF documents.
    
- Downloadable offline learning packages.
    

The platform will also provide an embeddable player and integration interfaces that allow other educational platforms to use its accessibility functionality.

**Main objective:** Make educational content accessible regardless of a learner's hearing ability, visual ability, device limitations or internet connectivity.

---

# 3. Project Scope and Main Modules

The current development scope consists of five main modules.

**Important scope decision:** The Career Gateway is part of the original hackathon challenge, but it will be implemented later. It is excluded from the current development scope until the educational accessibility modules are completed.

## Module A: Accessible Video Player

### Objective

Build an embeddable video player that provides an accessible learning experience for Deaf, hard-of-hearing, blind and visually impaired learners.

The player must support keyboard navigation, screen readers, customizable captions, sign-language interpretation and audio descriptions.

### Functional Requirements

**A.1. Video Playback**

- Play and pause educational videos.
    
- Seek forward and backward.
    
- Control playback volume.
    
- Support fullscreen playback.
    
- Provide accessible playback controls.
    

**A.2. Keyboard Accessibility**

- Support complete player operation using a keyboard.
    
- Provide logical keyboard navigation.
    
- Support appropriate keyboard shortcuts.
    
- Ensure controls are accessible without requiring a mouse.
    

**A.3. Screen Reader Accessibility**

- Provide meaningful accessible labels.
    
- Use semantic HTML elements.
    
- Implement appropriate ARIA attributes.
    
- Communicate control states to assistive technologies.
    
- Ensure playback controls can be understood and operated by screen-reader users.
    

**A.4. English and Amharic Captions**

- Display English captions.
    
- Display Amharic captions.
    
- Allow learners to switch between caption languages.
    
- Allow learners to disable captions.
    
- Synchronize captions with video playback.
    

**A.5. Caption Customization**

Allow learners to customize:

- Caption font size.
    
- Caption text color.
    
- Caption background color.
    
- Caption background opacity.
    
- Caption appearance for improved readability.
    

**A.6. Ethiopian Sign Language Window**

Provide a dedicated sign-language interpretation window inside the video player.

The window must:

- Display Ethiopian Sign Language interpretation.
    
- Be movable within the video player.
    
- Be resizable.
    
- Support minimizing and maximizing.
    
- Allow learners to enable or disable it.
    
- Support keyboard-accessible positioning and resizing.
    

The initial implementation may use educator-uploaded or professionally recorded Ethiopian Sign Language interpretation videos.

**A.7. Audio Description**

Support audio descriptions that communicate important visual information not otherwise available through spoken dialogue.

**A.8. Transcript Viewer**

Provide a synchronized transcript associated with the video.

The transcript should support:

- Reading lesson content.
    
- Navigating through transcript sections.
    
- Jumping to corresponding video timestamps.
    
- Searching transcript text.
    
- Displaying the available transcript language.
    

---

## Module B: Transcript Processing Pipeline

### Objective

Build a processing pipeline that transforms educational videos and audio into synchronized transcripts, translations and accessibility resources.

This module is responsible for preparing the content consumed by the accessible video player and other learning modules.

### Functional Requirements

**B.1. Media Upload**

Allow educators to upload supported educational media, including:

- Video files.
    
- Audio files.
    
- Existing subtitle files.
    

**B.2. Audio Extraction**

Extract audio from uploaded educational videos for transcription and further processing.

**B.3. Speech-to-Text Transcription**

Generate text transcripts from uploaded audio or video.

The transcription output should preserve timestamps so that it can be synchronized with video playback.

**B.4. Amharic Translation**

Translate available transcripts into Amharic while preserving the corresponding timestamps.

**B.5. Caption Generation**

Generate synchronized caption files.

Supported formats should include:

- WebVTT (.vtt).
    
- SRT (.srt), where appropriate.
    

**B.6. Transcript Editing and Review**

Allow educators to review and correct generated transcripts and translations before publishing them.

**B.7. Ethiopian Sign Language Integration**

Allow educators to upload and associate Ethiopian Sign Language interpretation videos with their educational lessons.

The interpretation video should be accessible through the video player.

**B.8. Audio Description Integration**

Allow audio description resources to be associated with educational lessons.

**B.9. Processing Outputs**

The processing pipeline should generate:

- Original-language transcripts.
    
- English captions, when available or generated.
    
- Amharic captions.
    
- Synchronized transcript data.
    
- Sign-language interpretation associations.
    
- Audio description resources.
    

The platform should support both automated processing and educator-provided accessibility resources.

---

## Module C: Offline Learning

### Objective

Enable learners to access educational materials without requiring a continuous internet connection.

The offline functionality must be optimized for low-cost Android devices and limited 3G connectivity.

### Functional Requirements

**C.1. Offline Package Generation**

Generate downloadable learning packages for individual lessons.

**C.2. Package Contents**

An offline package should contain:

- Compressed lesson audio.
    
- Plain-text lesson transcript.
    
- English captions, when available.
    
- Amharic captions, when available.
    
- Lightweight HTML lesson content.
    
- Available supporting educational resources.
    

**C.3. Package Download**

Allow learners to download complete lesson packages while connected to the internet.

**C.4. Offline Access**

Allow learners to access downloaded educational materials without an internet connection.

**C.5. Lightweight Content**

Optimize downloadable resources to reduce:

- File sizes.
    
- Download times.
    
- Mobile data consumption.
    
- Device storage requirements.
    

**C.6. Mobile Compatibility**

Ensure that offline learning works on low-cost Android smartphones.

**C.7. Connectivity Resilience**

The download experience should account for unreliable network connections and interrupted downloads.

---

## Module D: Accessible Document Processing

### Objective

Provide accessible versions of educational documents for learners who depend on screen readers, assistive technologies and alternative reading formats.

### Functional Requirements

**D.1. Accessible HTML Documents**

Generate structured HTML documents with:

- Semantic headings.
    
- Proper reading order.
    
- Accessible links.
    
- Structured lists.
    
- Screen-reader-compatible content.
    
- Appropriate language information.
    

**D.2. Tagged PDF Documents**

Generate tagged PDF documents that support assistive technologies.

The documents should provide:

- Proper document structure.
    
- Heading hierarchy.
    
- Logical reading order.
    
- Accessible text.
    
- Appropriate document language.
    
- Image descriptions.
    

**D.3. Image Descriptions**

Provide descriptions for meaningful images included in educational documents.

These descriptions should be available to screen-reader users through appropriate alternative text.

**D.4. Braille Export — Bonus Feature**

Support exporting educational documents or text into Braille Ready Format (.brf).

This is an additional feature beyond the core requirements.

---

## Module E: Integration SDK and API

### Objective

Ensure that AccessLearn operates inside the Savanna starter and can be integrated into other educational websites and platforms.

The accessibility solution must function as a reusable module rather than being restricted to a standalone application.

### E.1. Savanna Starter Compatibility

- The module must run inside the Savanna starter.
    
- It must follow the starter's existing architecture and conventions.
    
- It must integrate without unnecessarily replacing existing application functionality.
    

### E.2. Level 1: JavaScript Script-Tag Integration

**Mandatory minimum requirement for every team.**

Provide an embeddable JavaScript player that can be installed on another website using a simple HTML script tag.

Example:

```
<div id="accessible-player"></div>

<script
  src="https://yourdomain.com/accessible-player.js"
  data-lesson-id="lesson-001">
</script>
```

The external website should be able to display and operate the accessible player without rebuilding its functionality.

### E.3. Level 2: REST API and OpenAPI Specification

Provide REST API endpoints that allow external educational platforms to communicate with AccessLearn.

The API must have an OpenAPI specification.

Potential endpoints include:

```
POST /api/lessons
GET  /api/lessons/{id}

POST /api/lessons/{id}/process

GET  /api/lessons/{id}/captions
GET  /api/lessons/{id}/transcript
GET  /api/lessons/{id}/offline-pack
```

Provide:

- API documentation.
    
- Endpoint descriptions.
    
- Request and response examples.
    
- Authentication requirements.
    
- Error response definitions.
    
- OpenAPI specification.
    

### E.4. Level 3: Open Standards

Support appropriate open standards to improve interoperability.

The challenge identifies:

**LTI 1.3**

- Integration with learning management systems.
    

**schema.org/JobPosting**

- Standardized job listing information.
    

**Open Badges 3.0**

- Verifiable educational achievements and credentials.
    

For the current educational accessibility phase, LTI 1.3 is the relevant advanced integration target.

The JobPosting and Open Badges implementations will be deferred with the Career Gateway.

### E.5. Integration Acceptance Test

A judge should be able to install the module on another website within one hour using the documentation provided by the development team.

The integration documentation must be clear enough that an external developer can complete the installation without needing direct assistance from the original developers.

---

# 4. Ethiopian Localization and Environmental Requirements

The solution must be designed specifically for the Ethiopian environment.

These are cross-cutting requirements that apply throughout the platform.

## 4.1. Amharic and Ethiopian Script

- Support Amharic text.
    
- Correctly render Ethiopic characters.
    
- Support Amharic captions and transcripts.
    
- Ensure proper text display in educational documents.
    
- Support appropriate text direction and language metadata where necessary.
    

## 4.2. Ethiopian Calendar

Where dates are displayed in the platform, provide appropriate Ethiopian calendar support.

This includes relevant lesson-related dates and any other date-based interfaces introduced during implementation.

## 4.3. Low-Cost Android Compatibility

The platform must work on low-cost Android smartphones.

Avoid unnecessary resource consumption and ensure that essential features remain usable on devices with limited processing power and memory.

## 4.4. 3G Connectivity

Optimize the platform for slow internet connections.

Consider:

- Compressed media.
    
- Lightweight web pages.
    
- Efficient API requests.
    
- Small download packages.
    
- Avoiding unnecessary large assets.
    

## 4.5. Offline-First Experience

The platform must support access to downloaded learning materials without internet connectivity.

The offline experience should prioritize text and audio alternatives instead of requiring learners to download large video files.

---

# 5. Additional Features — Bonus Consideration

The following features are additional opportunities beyond the primary requirements.

## 5.1. Braille Export

Allow educational content to be exported in Braille Ready Format (.brf).

## 5.2. Recorded Live-Session Viewer

Build a viewer that allows learners to access recorded live educational sessions.

The viewer should support:

- Recorded video playback.
    
- Synchronized captions.
    
- Searchable transcripts.
    
- Recorded chat logs.
    
- Timestamp-based navigation.
    

These features should only be implemented after the primary requirements are functioning.

---

# 6. Ethiopian-Specific Non-Functional Requirements

The solution must satisfy the following non-functional requirements.

### Accessibility

- Keyboard accessibility.
    
- Screen-reader compatibility.
    
- Semantic HTML.
    
- Appropriate ARIA implementation.
    
- Customizable captions.
    
- Accessible document structure.
    

### Performance

- Lightweight frontend.
    
- Efficient media processing.
    
- Compressed downloads.
    
- Optimized API responses.
    
- Compatibility with low-cost devices.
    

### Reliability

- Reliable lesson playback.
    
- Accurate caption synchronization.
    
- Resilient offline downloads.
    
- Consistent access to downloaded materials.
    

### Interoperability

- Savanna starter compatibility.
    
- JavaScript script-tag installation.
    
- Documented REST API.
    
- OpenAPI specification.
    
- Appropriate open-standard support.
    

### Localization

- Amharic support.
    
- Ethiopic script support.
    
- Ethiopian calendar support where relevant.
    

### Maintainability

- Modular architecture.
    
- Reusable components.
    
- Clearly documented APIs.
    
- Separation of media processing, player and document functionality.
    

---

# 7. Overall System Workflow

The proposed system should follow this general workflow:

1. An educator uploads educational video, audio or document content.
    
2. The media processing pipeline extracts and prepares the necessary content.
    
3. Speech recognition generates transcripts where applicable.
    
4. Translation produces Amharic captions where required.
    
5. Educators review and correct the generated transcripts.
    
6. Educators associate Ethiopian Sign Language interpretation videos and audio descriptions.
    
7. The system prepares synchronized captions and transcript resources.
    
8. The document processing service generates accessible HTML and tagged PDF documents.
    
9. The offline service generates lightweight downloadable learning packages.
    
10. The embeddable player retrieves the prepared accessibility resources.
    
11. Learners access the educational content using the accessibility options that meet their needs.
    
12. External educational platforms integrate the module through the script tag or documented API.
    

---

# 8. Integration and Delivery Expectations

The project must provide the following deliverables:

1. A functioning module integrated into the Savanna starter.
    
2. An accessible embeddable video player.
    
3. A transcript processing pipeline.
    
4. English and Amharic caption support.
    
5. Ethiopian Sign Language video integration.
    
6. Audio description support.
    
7. Offline learning package generation.
    
8. Accessible HTML documents.
    
9. Tagged PDF documents with image descriptions.
    
10. A JavaScript script-tag integration mechanism.
    
11. REST API documentation with an OpenAPI specification, as the Level 2 target.
    
12. Clear installation and integration documentation.
    
13. A working demonstration of accessibility and offline functionality.
    

Additional deliverables may include Braille export, recorded live-session viewing and LTI 1.3 integration.

---

# 9. Development Scope and Deferred Functionality

## Current Development Scope

The current project focuses exclusively on educational accessibility infrastructure.

The development team will implement:

- Module A: Accessible Video Player.
    
- Module B: Transcript Processing Pipeline.
    
- Module C: Offline Learning.
    
- Module D: Accessible Document Processing.
    
- Module E: Integration SDK and API.
    

## Deferred Phase: Career Gateway

The original hackathon problem also requires a Career Gateway. However, this functionality is intentionally excluded from the current implementation phase.

It will be introduced after the educational accessibility modules have been completed.

The deferred Career Gateway requirements are:

**Accessible Job Opportunities**

- Accessible job cards.
    
- Audio summaries of job listings.
    
- Compatibility with 200% browser zoom.
    

**Verifiable Certificates**

- Shareable certificate verification links.
    
- Public certificate verification.
    
- Verifiable educational achievements.
    

**Advanced Standards**

- schema.org/JobPosting.
    
- Open Badges 3.0.
    

These requirements remain part of the overall hackathon challenge and must not be treated as permanently removed.

---

# 10. Success Criteria

The current phase will be considered successful when:

1. An educator can provide educational content.
    
2. The system can prepare accessible transcripts and captions.
    
3. Learners can switch between available English and Amharic captions.
    
4. Learners can use Ethiopian Sign Language interpretation.
    
5. The video player works with a keyboard and screen reader.
    
6. Audio descriptions can be accessed.
    
7. Learners can download offline learning packages.
    
8. Downloaded lessons remain accessible without internet connectivity.
    
9. Educational documents can be generated in accessible HTML and tagged PDF formats.
    
10. The module operates inside the Savanna starter.
    
11. An external website can install the player using a script tag.
    
12. The integration documentation allows a judge to install the module within one hour.
    
13. The experience works on low-cost Android devices and is optimized for 3G connectivity.
    
14. Amharic and Ethiopian script are correctly supported.
    

---

# 11. Final Project Vision

AccessLearn Ethiopia aims to remove technological and accessibility barriers that prevent learners from participating equally in digital education.

By combining accessible video playback, multilingual captions, Ethiopian Sign Language interpretation, audio descriptions, accessible documents and offline learning, the platform enables educational institutions to make their existing learning materials more inclusive.

Its embeddable architecture ensures that accessibility functionality can be integrated into existing educational platforms rather than requiring institutions to adopt an entirely new learning management system.

**The ultimate goal is to make every educational lesson accessible to every learner, regardless of their abilities, device limitations or internet connectivity.**