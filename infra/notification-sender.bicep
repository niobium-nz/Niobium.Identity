@description('Object ID of the matching Identity Function user-assigned managed identity.')
param principalId string

@allowed(['test', 'prod'])
param environmentName string

// Notification owns both resources. This assignment grants send access on one queue.
resource serviceBus 'Microsoft.ServiceBus/namespaces@2024-01-01' existing = {
  name: 'niobiumnotify-sb-${environmentName}'
}

resource queue 'Microsoft.ServiceBus/namespaces/queues@2024-01-01' existing = {
  parent: serviceBus
  name: 'notifycommand'
}

// Azure Service Bus Data Sender
var senderRole = subscriptionResourceId('Microsoft.Authorization/roleDefinitions', '69a216fc-b8fb-44d8-bc22-1f3c2cd27a39')

resource sender 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(queue.id, principalId, senderRole)
  scope: queue
  properties: {
    roleDefinitionId: senderRole
    principalId: principalId
    principalType: 'ServicePrincipal'
  }
}
