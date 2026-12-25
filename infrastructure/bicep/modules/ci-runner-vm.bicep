// infrastructure/bicep/modules/ci-runner-vm.bicep
// One self-hosted CI runner VM (projects/ci-self-hosting-r1 design section 2.2; spec FR-13, NFR-04).
//
// Binding rules. Enforced by: tests/Spaarke.ArchTests/CiRunnerBicepGuardTests.cs
//   - the VM has no managed identity and nothing here grants it a role: a CI machine holds no Azure identity;
//   - the network security group has no inbound allow rule, and denies all inbound explicitly.
// Also: SSH public key only, no password authentication; no secret or runner registration token is a parameter.
//
// The network is deliberately separate from the application network (modules/vnet.bicep): CI machines have no route to
// application resources. Every VM of the stack shares it, so the stack deploys this module one instance at a time.

targetScope = 'resourceGroup'

// ============================================================================
// PARAMETERS (defaults live in stacks/ci-runners.bicep)
// ============================================================================

@description('Azure region for every resource')
param location string

@description('Number of this VM within the stack, from 1. Names every per-VM resource.')
@minValue(1)
param vmNumber int

@description('VM size')
param vmSize string

@description('OS disk size in GiB (Premium SSD)')
param osDiskSizeGb int

@description('Name of the administrator account')
param adminUsername string

@description('SSH public key of the administrator. A public key, not a secret.')
param adminPublicKey string

@description('Tags applied to all resources')
param tags object

// ============================================================================
// VARIABLES
// ============================================================================

var suffix = padLeft(string(vmNumber), 2, '0')
var vmName = 'vm-ci-runner-${suffix}'

// customData cannot be changed on an existing VM: the stack deploys only VMs that do not exist yet (vmNumbers). Line endings are normalized so that a Windows checkout (CRLF) and a
// Linux checkout (LF) send the same bytes.
var cloudInit = replace(loadTextContent('../../../scripts/ci-runners/cloud-init.yaml'), '\r\n', '\n')

// ============================================================================
// NETWORK - shared by the runner VMs
// ============================================================================

resource nsg 'Microsoft.Network/networkSecurityGroups@2024-05-01' = {
  name: 'nsg-ci-runners'
  location: location
  tags: tags
  properties: {
    securityRules: [
      {
        // Overrides the default AllowVnetInBound and AllowAzureLoadBalancerInBound rules.
        name: 'DenyAllInbound'
        properties: {
          priority: 4096
          direction: 'Inbound'
          access: 'Deny'
          protocol: '*'
          sourceAddressPrefix: '*'
          sourcePortRange: '*'
          destinationAddressPrefix: '*'
          destinationPortRange: '*'
        }
      }
    ]
  }
}

resource vnet 'Microsoft.Network/virtualNetworks@2024-05-01' = {
  name: 'vnet-ci-runners'
  location: location
  tags: tags
  properties: {
    addressSpace: {
      addressPrefixes: [
        '10.250.0.0/24'
      ]
    }
    subnets: [
      {
        name: 'snet-ci-runners'
        properties: {
          addressPrefix: '10.250.0.0/24'
          networkSecurityGroup: {
            id: nsg.id
          }
        }
      }
    ]
  }
}

// ============================================================================
// PER-VM RESOURCES
// ============================================================================

// Outbound only: the NSG denies all inbound.
resource publicIp 'Microsoft.Network/publicIPAddresses@2024-05-01' = {
  name: 'pip-ci-runner-${suffix}'
  location: location
  tags: tags
  sku: {
    name: 'Standard'
  }
  properties: {
    publicIPAllocationMethod: 'Static'
  }
}

resource nic 'Microsoft.Network/networkInterfaces@2024-05-01' = {
  name: 'nic-ci-runner-${suffix}'
  location: location
  tags: tags
  properties: {
    ipConfigurations: [
      {
        name: 'ipconfig1'
        properties: {
          privateIPAllocationMethod: 'Dynamic'
          subnet: {
            id: vnet.properties.subnets[0].id
          }
          publicIPAddress: {
            id: publicIp.id
          }
        }
      }
    ]
  }
}

resource vm 'Microsoft.Compute/virtualMachines@2024-07-01' = {
  name: vmName
  location: location
  tags: tags
  properties: {
    hardwareProfile: {
      vmSize: vmSize
    }
    securityProfile: {
      securityType: 'TrustedLaunch'
      uefiSettings: {
        secureBootEnabled: true
        vTpmEnabled: true
      }
    }
    storageProfile: {
      // Ubuntu 24.04 LTS; the 'server' SKU of this offer is the Gen2 image.
      imageReference: {
        publisher: 'Canonical'
        offer: 'ubuntu-24_04-lts'
        sku: 'server'
        version: 'latest'
      }
      osDisk: {
        name: 'osdisk-ci-runner-${suffix}'
        createOption: 'FromImage'
        caching: 'ReadWrite'
        diskSizeGB: osDiskSizeGb
        // A deleted VM takes its disk with it, so a re-image is delete and redeploy.
        deleteOption: 'Delete'
        managedDisk: {
          storageAccountType: 'Premium_LRS'
        }
      }
    }
    osProfile: {
      computerName: 'ci-runner-${suffix}'
      adminUsername: adminUsername
      customData: base64(cloudInit)
      linuxConfiguration: {
        disablePasswordAuthentication: true
        ssh: {
          publicKeys: [
            {
              path: '/home/${adminUsername}/.ssh/authorized_keys'
              keyData: adminPublicKey
            }
          ]
        }
      }
    }
    networkProfile: {
      networkInterfaces: [
        {
          id: nic.id
        }
      ]
    }
    diagnosticsProfile: {
      bootDiagnostics: {
        // No storageUri: managed storage.
        enabled: true
      }
    }
  }
}

// ============================================================================
// OUTPUTS
// ============================================================================

output vmName string = vm.name
output vmId string = vm.id
output privateIp string = nic.properties.ipConfigurations[0].properties.privateIPAddress
