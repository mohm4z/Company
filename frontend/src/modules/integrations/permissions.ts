/**
 * Same strings as the backend (`IntegrationPermissions`, docs/plans/INTEGRATION-PLAN.md §14). Show/hide only: the screens'
 * buttons follow each DTO's `actions`, and the API checks every request itself.
 */
export const integrationsPermissions = {
  /** Overview, connections, bindings, calls metadata, async requests, inbound messages, partners. */
  view: 'Integration.Connections.View',
  /** Masked request / response bodies. */
  viewPayloads: 'Integration.Payloads.View',
  /** Settings, policies, enable / disable, test, bindings, partners. */
  manage: 'Integration.Connections.Manage',
  /** Set secrets, create and revoke partner keys. */
  manageSecrets: 'Integration.Secrets.Manage',
  /** Replay and cancel async requests, replay inbound messages. */
  replay: 'Integration.Messages.Replay',
  /** Background jobs of Integration (Integration.Worker, docs/plans/INTEGRATION-PLAN.md I9); the Jobs module uses them. */
  jobs: {
    view: 'Integration.Jobs.View',
    manage: 'Integration.Jobs.Manage',
  },
} as const;

/** Every read screen opens with View or Manage (the API accepts either). */
export const readIntegrations = [integrationsPermissions.view, integrationsPermissions.manage] as const;
