import { defineConfig } from 'vitepress'

export default defineConfig({
  title: 'Bobcat',
  description: 'Author, specify, and supervise integration tests in .NET',
  base: '/',
  cleanUrls: true,
  head: [
    ['link', { rel: 'icon', type: 'image/png', sizes: '64x64', href: '/bobcat-favicon-64.png' }],
    ['link', { rel: 'icon', type: 'image/png', sizes: '48x48', href: '/bobcat-favicon-48.png' }],
    ['link', { rel: 'icon', type: 'image/png', sizes: '32x32', href: '/bobcat-favicon-32.png' }],
    ['link', { rel: 'icon', type: 'image/png', sizes: '16x16', href: '/bobcat-favicon-16.png' }],
    ['link', { rel: 'apple-touch-icon', sizes: '180x180', href: '/bobcat-apple-touch-icon.png' }],
    ['meta', { property: 'og:image', content: 'https://bobcat.jasperfx.net/bobcat-social-dark-1280x640.png' }],
    ['meta', { name: 'twitter:card', content: 'summary_large_image' }]
  ],
  themeConfig: {
    logo: { light: '/bobcat-avatar-light-512.png', dark: '/bobcat-avatar-dark-512.png', alt: 'Bobcat' },
    siteTitle: 'Bobcat',
    nav: [
      { text: 'Tutorials', link: '/tutorials/' },
      { text: 'Guides', link: '/getting-started' },
      { text: 'Supervising', link: '/parallel-ready-suites' },
      { text: 'Support Plans', link: 'https://jasperfx.net/support-plans/' },
      { text: 'Join Chat', link: 'https://discord.gg/WMxrvegf8H' }
    ],
    sidebar: [
      {
        text: 'Tutorials',
        collapsed: false,
        items: [
          { text: 'Overview', link: '/tutorials/' },
          { text: 'Test Automation Strategy', link: '/tutorials/test-automation-strategy' },
          { text: 'Specifications with Code', link: '/tutorials/specifications-with-code' },
          { text: 'Data Intensive Specifications', link: '/tutorials/data-intensive-specifications' },
          { text: 'Integrating with CI', link: '/tutorials/continuous-integration' },
          { text: 'Integrating with Your IDE', link: '/tutorials/ide-integration' },
          { text: 'Event Modeling and SDD', link: '/tutorials/event-modeling' },
          { text: 'Reliable Integration Testing', link: '/tutorials/reliable-integration-testing' },
          { text: 'Test Infrastructure with Aspire', link: '/tutorials/aspire-test-infrastructure' },
          { text: 'Agent Friendly Tests', link: '/tutorials/agent-friendly-tests' }
        ]
      },
      {
        text: 'Guides',
        collapsed: false,
        items: [
          { text: 'Getting Started', link: '/getting-started' },
          { text: 'Writing Specifications', link: '/marker-steps' },
          { text: 'Expected Objects', link: '/expected-objects' },
          { text: 'Rules for Any History', link: '/any-history' },
          { text: 'Shouldly Assertions as Steps', link: '/shouldly' },
          { text: 'Custom Telemetry on Failure', link: '/failure-telemetry' },
          { text: 'Your Application\'s Logs', link: '/app-logs' },
          { text: 'Snapshot Checks', link: '/snapshots' },
          { text: 'Bobcat with xUnit.net', link: '/xunit' },
          { text: 'Bobcat with TUnit', link: '/tunit' },
          { text: 'Bobcat with NUnit', link: '/nunit' },
          { text: 'Bobcat with MSTest', link: '/mstest' },
          { text: 'Integrations', link: '/integrations/' },
          { text: 'The `bobcat` Tool', link: '/bobcat-tool' },
          { text: 'Reviewing Specifications', link: '/reviewing-specifications' },
          { text: 'Living Documentation', link: '/living-docs' },
          { text: 'The Bobcat UI', link: '/bobcat-ui' },
          { text: 'Querying Runs from the CLI', link: '/agent-queries' },
          { text: 'Spec Identities', link: '/spec-identities' },
          { text: 'The Resident Runner', link: '/resident-runner' },
          { text: 'Diagnostics', link: '/diagnostics' },
          { text: 'Error Reference', link: '/errors/' },
          { text: 'Version Compatibility', link: '/compatibility' }
        ]
      },
      {
        text: 'Supervising',
        collapsed: false,
        items: [
          { text: 'Parallel-Ready Suites', link: '/parallel-ready-suites' },
          { text: 'Local Commit-and-Push Gates', link: '/local-gates' },
          { text: 'Supervising JVM Test Suites', link: '/jvm-test-suites' },
          { text: 'What a Run Publishes', link: '/monitor-design' },
          { text: 'Warm Runs for Projected Suites', link: '/warm-projected-runs' }
        ]
      }
    ],
    socialLinks: [{ icon: 'github', link: 'https://github.com/JasperFx/bobcat' }],
    search: { provider: 'local' },
    editLink: {
      pattern: 'https://github.com/JasperFx/bobcat/edit/main/docs/:path',
      text: 'Suggest an edit to this page'
    },
    footer: {
      message: 'Released under the MIT License.',
      copyright: 'Copyright © JasperFx'
    },
    outline: [2, 3]
  },
  // docs/agents/ is the repository's CLAUDE.md, split by area (bobcat#605), not part of the site.
  srcExclude: ['agents/**'],
  ignoreDeadLinks: [/^https?:\/\/localhost/, /Directory\.Packages\.props$/],
  markdown: {
    theme: { light: 'github-light', dark: 'github-dark' },
    lineNumbers: false
  }
})
